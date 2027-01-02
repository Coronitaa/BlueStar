# CI de la migración a Blood — workflows sin activar

Los cuatro workflows de esta carpeta **no están activos**: viven en
`docs/ci/` a propósito y GitHub no los ejecuta desde acá. Activarlos es
copiarlos a `.github/workflows/`, y eso es decisión explícita de Valen
(el conector de GitHub tampoco puede crear archivos de workflow: 403
«Resource not accessible by integration», ver `docs/BLOOD_MIGRATION.md`).

## Qué hace cada uno

| Archivo | Qué corre | ¿Publica algo? |
|---|---|---|
| `blood-migration.yml` | `blood check/test/lint/build` + smoke en Linux x64 y arm64 (con wgpu-native pineado instalado antes de compilar, vía BA); Windows x64 experimental (`continue-on-error`) | No. `contents: read` |
| `package-blood.yml` | Empaqueta portables linux-x64, linux-arm64 (tar.gz + AppImage) y win-x64 experimental (zip portable + Setup Inno, con smoke de instalación silenciosa), con el motor Rust, Inno Setup 6.7.3 y wgpu-native v29.0.1.1 (sha256, x64+aarch64) pineados; el smoke Linux exige `wgpu_lib_packaged=1`, `lib/libwgpu_native.so` y dependencia DT_NEEDED en el binario | No crea releases; sube artefactos del run. `contents: read`. **Ojo: al activarlo, cualquier push de tag `v*` dispara el empaquetado** |
| `catalog-sync.yml` | Genera el snapshot del catálogo Steam con el generador Blood y lo sube a la release `catalog-latest` de `Coronitaa/BlueStar-Catalog` | **Sí, automático**: cron domingo 04:00 UTC, `contents: write` |
| `community-stats-sync.yml` | Genera `community-stats.json` y lo sube a la misma release `catalog-latest` | **Sí, automático**: cron diario 06:00 UTC, `contents: write` |

## Riesgos antes de activar

- **Catalog/community encienden publicación automática.** En cuanto el
  archivo está en `.github/workflows/` en la **rama default**, el cron
  empieza a publicar sin que nadie apriete nada. Si el workflow .NET
  equivalente sigue activo, los dos van a pisarse la misma release
  `catalog-latest`: desactivar/borrar el .NET en el mismo cambio.
- **El cron solo corre desde la rama default del repo.** Copiar estos
  archivos a una rama feature no programa nada; y `workflow_dispatch`
  solo aparece en la UI si el archivo existe en la rama default (después
  sí se puede elegir otra rama para correrlo).
- **Brecha PICS (catálogo):** según `docs/BLOOD_MIGRATION.md`, el
  cableado en vivo (GetAppList/GetItems/community-stats, vía F) está
  verificado offline/temporal sin publicar, pero PICS/SteamKit2 no está
  portado: sin semilla + enriquecer, el generador sale con exit 1
  honesto en vez de publicar incompleto. La primera corrida real en un
  runner (DNS público) todavía no está probada.
- **Snapshot vacío (community):** si el fetch devuelve vacío, el paso de
  publicación lo saltea sin pisar el snapshot bueno (validador exit 2 =
  skip). No «arreglar» eso sin entenderlo.
- **Pins que fallan cerrado:** actions pineadas por SHA, motor Rust
  pineado a un commit, instaladores Blood y appimagetool verificados
  por SHA-256. Si upstream rota algo, el job falla en vez de ejecutar
  código nuevo sin auditar. Actualizar un pin es un cambio deliberado:
  auditar lo nuevo, verificar el hash/SHA contra la fuente oficial y
  recién ahí editar (ver «Cómo actualizar los pins»).

## Activación paso a paso (para Valen)

Hacerlo de a uno, en este orden (de menor a mayor riesgo):

1. **`blood-migration.yml`** (no publica nada):
   - Copiar a `.github/workflows/blood-migration.yml` y pushear.
   - Disparar a mano con *Run workflow* (`workflow_dispatch`) o pushear
     un cambio en `blood/**` a `feat/blood-migration`.
   - Esperado: Linux x64/arm64 en verde; Windows puede fallar sin
     tapar el resto (experimental).
2. **`package-blood.yml`** (artefactos, sin release):
   - Copiar a `.github/workflows/package-blood.yml`.
   - Probar primero con *Run workflow*, **no** con un tag: revisar los
     artefactos `bluestar-blood-linux-*` / `bluestar-blood-win-x64` y
     que el `VERSION` del tar.gz Linux diga `wgpu_lib_packaged=1`.
   - En la primera corrida verificar también los dev packages de la
     GUI (Wayland/XCB/xkbcommon/FreeType/HarfBuzz/Fontconfig, ver
     `docs/GUI_BUILD_LINUX.md`): el workflow solo instala
     `unzip`/`binutils`/deps de AppImage y asume el resto de la
     imagen del runner; si faltan, agregarlos explícitos.
   - Recién cuando el portable convenza, dejar que los tags `v*` lo
     disparen solos.
3. **`community-stats-sync.yml`** y **`catalog-sync.yml`** (publican):
   - Antes: confirmar que los secrets existen en el repo:
     `STEAM_API_KEY` (solo catálogo; o pasarlo como input del dispatch),
     `BLUESTAR_COMMUNITY_STATS_URL`, `BLUESTAR_RATINGS_URL` y
     `CATALOG_PUBLISH_TOKEN` (token con permiso de release en
     `Coronitaa/BlueStar-Catalog`).
   - En el **mismo cambio**: desactivar o borrar el workflow .NET
     equivalente en `.github/workflows/`, para que no publiquen los dos.
   - Copiar el archivo Blood, pushear a la rama default y disparar una
     corrida manual de prueba **antes** de que llegue el primer cron.
   - Verificar la release `catalog-latest` en `BlueStar-Catalog`:
     assets nuevos, fecha/título correctos y que la app lee el snapshot.
   - Si algo sale mal: *Actions → workflow → ⋯ → Disable workflow*
     frena el cron al instante; borrar el archivo de
     `.github/workflows/` lo desactiva del todo. El snapshot anterior
     se recupera re-subiendo el asset previo a la release.

## Cómo actualizar los pins

- **Actions** (`actions/checkout`, `actions/upload-artifact`,
  `dtolnay/rust-toolchain`): pineadas por SHA completo con la versión en
  comentario. Para subir: `git ls-remote https://github.com/<owner>/<repo>.git refs/tags/<tag>`
  y reemplazar SHA + comentario en los cuatro archivos. Nota: en
  `dtolnay/rust-toolchain` el pin es el head de la rama `stable` al
  2026-12-31 y el toolchain se pide con `with: toolchain: stable`; el
  Rust stable en sí sigue siendo flotante por diseño.
- **Motor Rust** (`Coronitaa/DepotDownloaderMod`): `ref:` pineado al
  head de `feat/rust-rewrite` verificado el 2027-01-02
  (`3a53a3dd2f11ffedda569e9b9d2ad2c4cab14762`, vía AV con login QR;
  la vía BA subió los 6 pins que habían quedado en `75969cf`). Para subirlo:
  `git ls-remote https://github.com/Coronitaa/DepotDownloaderMod.git refs/heads/feat/rust-rewrite`
  y actualizar el pin en **los 4 workflows (6 jobs)**: desde la
  auditoría Z todos construyen la staticlib del motor. Actualizar
  solo `package-blood.yml` dejaría 4 pins viejos.
- **Instalador Blood Linux** (`BLOOD_INSTALL_SHA256` en cada workflow):
  hash de `https://blood-lang.org/install.sh` verificado el 2026-12-31.
  Si el job empieza a fallar en la verificación, bajar el script nuevo,
  auditarlo, y solo entonces actualizar el hash en los cuatro archivos.
  El instalador además verifica el tarball del release contra su
  `SHA256SUMS.txt` (fail-closed). La rotación ya está explicada y
  re-auditada (vía V, 2026-12-31): el hash auditado el 2026-12-30
  (`29e42b57…b526251`) era el `install.sh` del tag v0.0.28; upstream
  publicó v0.0.29 el 2026-12-31 y `blood-lang.org/install.sh` pasó a
  servir el script de ese tag (`aa370ee4…a6e`, idéntico al de HEAD),
  que es el pin vigente en los cuatro workflows. El diff entre
  scripts es solo el mensaje final (hint de PATH); red, checksums
  fail-closed, escrituras bajo `--root` y ausencia de sudo/telemetría
  se re-auditaron sin cambios. Instalar `--version 0.0.28` con el
  script nuevo era equivalente al auditado original; con el pin
  actual el script instala su propio tag (v0.0.29).
- **Instalador Blood Windows** (`install.ps1`): pineado al commit del
  tag `v0.0.29` de `anomalyco/blood`
  (`e81cbcb1b714fe58b5f7105029795fb684385674`) con hash
  `65312de2da87419dd4a60c38e50d41441c3e292e21a97235ced05e5b0eee9c50`
  verificado en el propio paso (receta de la evaluación vía V,
  2026-12-31). Al subir `BLOOD_VERSION`, actualizar URL + hash juntos.
- **Blood v0.0.29 adoptado en la vía AJ** (tag `e81cbcb1…`,
  2026-12-31; pines subidos el 2027-01-01): `BLOOD_VERSION: "0.0.29"`
  en los cuatro workflows, `BLOOD_INSTALL_SHA256` sin cambio
  (`aa370ee4…a6e`, ya era el script del tag v0.0.29), `install.ps1`
  al commit y hash del punto anterior, y `toolchain: "0.0.29"` en
  `blood/package.blood`. No es un bump de CI: son 717 commits, 365
  reglas de migración y 193 firmas removidas, así que la adopción
  fue con `blood rewrite` (0 archivos cambiados) +
  `validate_paths: false` explícito en los `zip.Options` de
  producción (el default nuevo rechaza backslash y rompía ZIPs
  Windows legítimos; la extracción confinada propia sigue siendo
  la autoridad anti zip-slip) + suite completa 687/687 en VM
  linux-x64 con IR linux-arm64/windows-x64. Sin dependencia
  `crypto.awslc` ni grants `Random` nuevos. **CI real todavía no
  corrió**: los workflows siguen sin activar en `docs/ci/`, así que
  estos pines están verificados contra la receta y la VM, no
  contra un runner.
- **wgpu-native en CI** (vía BA): los jobs Linux de
  `blood-migration.yml` y `package-blood.yml` instalan wgpu-native
  pineado antes de compilar/empaquetar, con
  `sh blood/tools/build-gui-linux.sh --install-only`. El pin
  (versión v29.0.1.1, asset y SHA-256 por arquitectura x86_64/
  aarch64) vive solo en ese script; upstream no publica checksums,
  así que actualizarlo es descargar el asset nuevo, auditarlo y
  recién ahí cambiar versión + hashes en el script. Sin este paso
  el binario compila sin renderer y el portable Linux sale con
  `wgpu_lib_packaged=0` (GUI degradada, brecha de la vía AX);
  `package-blood.yml` además pasa `WGPU_LIB=/usr/local/lib/libwgpu_native.so`,
  `--require-wgpu` al empaquetador y verifica
  `wgpu_lib_packaged=1` + `lib/libwgpu_native.so` en el smoke, así
  un artefacto sin wgpu hace fallar el job en vez de salir en
  silencio. Windows sigue sin empaquetar `wgpu_native.dll` hasta
  el `dumpbin` real.
- **Licencias en CI**: `package-blood.yml` pasa `--strict-licenses`
  (Linux) y `-StrictLicenses` (Windows); los textos completos de
  wgpu-native y WebView2Loader están vendorizados en
  `blood/tools/licenses/` (vía V), así que un artefacto `notice-only`
  hace fallar el job en vez de salir en silencio. El job Windows
  sigue `continue-on-error` (experimental), así que ahí strict avisa
  sin bloquear.
- **appimagetool**: hashes por arquitectura en la matriz de
  `package-blood.yml`, del release oficial 1.9.0, verificados el
  2026-12-31. Al subir la versión, bajar ambos AppImage del release
  oficial y recalcular `sha256sum`.

## Concurrencia y timeouts

- `blood-migration`: un push nuevo cancela la corrida anterior de la
  misma rama (solo chequea, no publica). Timeout 30 min Linux / 45
  Windows.
- `package-blood`: se encola por ref, no cancela empaquetados. Timeout
  60 min por job.
- `catalog-sync` / `community-stats-sync`: se encolan y nunca se
  cancelan a mitad de una subida. Timeout 60 / 30 min.
