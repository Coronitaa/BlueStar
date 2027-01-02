# Empaquetado portable (Blood)

Empaquetado de la migración a Blood. El layout toma como referencia el
empaquetado .NET vigente (`build-release.ps1`, `installer.iss`,
`packaging/linux/`), sin copiar binarios de ahí: el contenido es el binario
Blood más el motor de depots en Rust (`Coronitaa/DepotDownloaderMod`,
`rust/`).

## Qué contiene cada portable

| Archivo | Qué es |
|---|---|
| `bluestar` / `bluestar.exe` | BlueStar compilado con Blood (toolchain fijada en `blood/package.blood`). |
| `DepotDownloaderMod` / `.exe` | Motor Rust como proceso sidecar de descargas; debe quedar junto al binario principal. Blood lo resuelve junto al ejecutable si existe; `BLUESTAR_DEPOT_ENGINE` lo pisa si está seteada (en Linux, `run-bluestar.sh` también la setea). |
| `lib/libdepotdownloader_mod.so` / `lib/depotdownloader_mod.dll` + `include/depotdownloader_mod.h` | Librería FFI del motor y su header C, si la build del motor la produjo. Para integración en proceso; el uso normal no la necesita. |
| `lib/libwgpu_native.so` | Solo Linux, si `ldd`/`$WGPU_LIB` la resolvió fuera del sistema; en el artefacto de CI viaja siempre (`--require-wgpu`, vía BA), en build local solo si se resolvió. En Windows `wgpu_native.dll` todavía **no** se empaqueta (falta `dumpbin` real, ver brechas). |
| `WebView2Loader.dll` | Solo Windows: loader del runtime WebView2 junto al exe, desde `blood/native/webview/vendor/<arch>/` (lo prepara `blood/tools/build-webview-native.ps1`) o `-WebView2Loader`. Si falta, el script avisa, marca `webview2_loader=missing` en `VERSION` y sigue (`-RequireWebView2Loader` lo vuelve error). |
| `LICENSE` | GPL-3.0 de BlueStar. |
| `LICENSE-DepotDownloaderMod` | GPL-3.0-or-later del motor Rust. Viaja **siempre** que el motor se redistribuye, también con `--engine-bin`/`-EngineBin` precompilado: sale de la fuente del motor, de `--engine-license`/`-EngineLicense`, o como fallback avisado del `LICENSE` GPL-3 de este repo. Solo se omite con `--no-engine`/`-NoEngine`. |
| `LICENSE-wgpu-native.md` (+ `licenses/wgpu-native-*`) | Aviso de licencia de wgpu-native (MIT OR Apache-2.0), siempre, más los textos completos MIT/Apache-2.0 vendorizados en `blood/tools/licenses/wgpu-native/` (vía V) copiados a `licenses/`. |
| `LICENSE-WebView2Loader.md` (+ `licenses/WebView2Loader-*`) | Solo Windows: aviso BSD-3-Clause del loader, siempre, más el texto completo vendorizado en `blood/tools/licenses/WebView2Loader/LICENSE.txt` (vía V) copiado a `licenses/`. |
| `README.md` | Uso y verificación (desde `packaging/blood/portable-README.md`). |
| `VERSION` | Versión, plataforma, toolchain y motor incluido. |
| `SHA256SUMS` | SHA-256 de cada archivo del paquete. |
| `share/applications/bluestar.desktop`, icono | Solo Linux (tar.gz/AppImage). Declara los cuatro `MimeType=x-scheme-handler/{nxm,vortex,nxm-protocol,bluestar};` con `Exec=bluestar %u` (una sola URL como argv[1]). Además, al abrir la GUI la app escribe su `.desktop` de usuario en la ruta XDG de aplicaciones y pide el default a `xdg-mime` (vía AP; opt-out `BLUESTAR_NO_PROTOCOL_REGISTRATION=1`). |
| `.portable` | Solo Windows; mismo marcador que el zip .NET. |

Cada artefacto lleva además un `.sha256` hermano y un `SHA256SUMS`
combinado en la carpeta de salida, solo con los artefactos de esa
corrida (antes barría todo `dist/blood/`, incluidos artefactos viejos).

## Orden de build y layout nativo por target

El binario Blood linkea la staticlib del motor (`depotdownloader_mod`,
declarada en `blood/package.blood`), así que los scripts construyen en
este orden, nunca Blood antes que el motor:

1. **Motor**: `cargo build --release --locked` en `--engine-src`/
   `-EngineSrc` (con `--target` si se pasa `CARGO_TARGET`/`-CargoTarget`),
   o artefactos precompilados (`--engine-bin`, `--engine-static-lib`, …).
2. **Depósito por target**: la staticlib queda en
   `blood/native/linux-<arch>/libdepotdownloader_mod.a` o
   `blood/native/windows-<arch>/` (`.lib` y `.a`, mismos bytes: qué
   nombre/formato espera el linker de Blood en Windows está sin verificar
   con un link real). Como hoy `package.blood` declara
   `lib_dirs: ["native"]` plano, sin subdir por target, los scripts dejan
   además una **copia plana** en `blood/native/` con marcador
   `.depotdownloader_mod.target` (target, origen y SHA-256) y avisan si
   reemplaza la de otro target. Es un fallback honesto: cuando
   `package.blood` declare `lib_dirs` por target, la copia plana sobra.
   Todo `blood/native/` salvo `webview/` está gitignored: nada de esto
   se commitea.
3. **`blood build`**. Sin staticlib disponible y sin binario Blood
   precompilado, el script **falla temprano** con el motivo: un árbol
   limpio no linkea sin el motor (esto también aplica a `--no-engine`,
   que omite el sidecar pero no el link FFI).
4. **Stage** del portable y artefacto reproducible (ver abajo).

Ambos scripts aceptan `--dry-run`/`-DryRun`: imprimen el plan (orden,
rutas, licencias) sin compilar ni escribir nada.

## Cómo se construye

Linux x64/arm64 (tar.gz, AppImage opcional):

```sh
# Con el motor desde su fuente (cargo en PATH o $CARGO, blood en PATH o $BLOOD):
packaging/blood/package-linux.sh --engine-src ../DepotDownloaderMod/rust

# Con binarios ya compilados (p. ej. cross o CI por etapas):
packaging/blood/package-linux.sh --arch arm64 \
  --blood-bin ./bluestar --engine-bin ./DepotDownloaderMod

# AppImage además del tar.gz (requiere appimagetool en PATH o $APPIMAGETOOL):
packaging/blood/package-linux.sh --engine-src ../DepotDownloaderMod/rust --appimage
```

Salida en `dist/blood/` (fuera de git): `BlueStar-v<ver>-blood-linux-<arch>.tar.gz`
reproducible (mtimes del stage normalizados a `SOURCE_DATE_EPOCH`, default
0; `--sort=name`, owner 0, `--mtime`, `gzip -n`) y, si se pidió y hay
`appimagetool`, el `.AppImage` con el mismo contenido bajo
`usr/lib/bluestar/` (mismo layout que el AppImage .NET), con
`SOURCE_DATE_EPOCH` exportado y mtimes del AppDir normalizados (mksquashfs
lo respeta; la reproducibilidad bit a bit del AppImage completo no está
garantizada). Sin `appimagetool` el script avisa y sigue solo con el
tar.gz; `--require-appimage` lo vuelve error. La arch destino debe
coincidir con el host salvo que se pasen binarios precompilados: arm64 se
construye en un runner arm64, no se finge cross en x64.

Windows x64 (zip portable), en Windows o CI `windows-latest`:

```powershell
pwsh packaging/blood/package-windows.ps1 -EngineSrc ..\DepotDownloaderMod\rust
```

Salida: `BlueStar-v<ver>-Portable-win-x64.zip` (el nombre que el updater busca), reproducible: el zip
se escribe a mano (ya no `Compress-Archive`, que embebe mtimes reales y
orden no garantizado) con entradas ordenadas por ruta y mtime
`SOURCE_DATE_EPOCH` (default 0, clamp al mínimo del formato zip,
1980-01-01); README/VERSION/SHA256SUMS van con LF y UTF-8 sin BOM para
que PowerShell 5.1 y pwsh 7 produzcan lo mismo. El script acepta
`-Arch arm64` pero avisa: Windows arm64 es solo cross/ABI-check en Blood
0.x y no es target de entrega.

CI: `docs/ci/package-blood.yml` define la matriz (linux-x64, linux-arm64,
windows-x64) que compila Blood + motor y sube los portables como
artefactos. Está **sin activar**: vive en `docs/ci/` y no toca
`.github/workflows/`; activarlo es decisión de Valen.

## Qué falta (brechas)

- **Instalador Windows (Inno Setup) y MSIX**: Blood tiene
  `packaging/blood/installer-blood.iss` (mismo AppId que el .NET) y
  `package-windows.ps1 -BuildSetup` lo compila desde el stage
  compartido; falta compilarlo/probarlo en Windows real y la CI sigue
  sin activar. MSIX solo si hay Store (docs/PACKAGING_WINDOWS.md).
- **Firma de código**: sin firmar en todas las plataformas (el .NET firma
  con certificado propio en `build-release.ps1`). SmartScreen/Gatekeeper
  van a avisar hasta que haya certificado y firma en CI.
- **GUI wgpu**: el portable trae el binario Blood actual con la GUI
  completa (sin argumentos o con `--gui` abre la GUI; `cli` es el CLI).
  Lo no verificado es el runtime Windows/arm64 real, no la superficie:
  ver `docs/WINDOWS_TEST_CHECKLIST.md`.
- **Dependencias nativas Linux**: el binario Blood linkea dinámicamente
  `libwgpu_native.so` (dep `ui`, con RUNPATH de la máquina de build) y
  libs del sistema (wayland-client, xkbcommon, xcb, harfbuzz, fontconfig,
  freetype). El script empaqueta `libwgpu_native.so` en `lib/` cuando
  `ldd` lo resuelve fuera de las rutas del sistema (o con `$WGPU_LIB`) y
  `run-bluestar.sh`/AppRun lo exponen vía `LD_LIBRARY_PATH`; ejecutar
  `./bluestar` directo sin wgpu instalado puede fallar al cargar. El resto
  de libs se asumen del sistema: no hay bundle completo tipo AppImage
  linuxdeploy todavía. En CI lo provee el job Linux de
  `docs/ci/package-blood.yml` (vía BA): instala wgpu-native pineado
  con `blood/tools/build-gui-linux.sh --install-only`, pasa
  `WGPU_LIB=/usr/local/lib/libwgpu_native.so` y `--require-wgpu`, y
  el smoke exige `wgpu_lib_packaged=1`; un portable sin wgpu hace
  fallar el job. A mano, `--require-wgpu` da la misma garantía.
- **CI sin activar**: el workflow de empaquetado está en `docs/ci/`
  pendiente de aprobación; hasta entonces los artefactos se generan a mano
  con los scripts de `packaging/blood/`. Tampoco publica releases: solo
  sube artefactos del run.
- **AppImage**: depende de `appimagetool` externo (el .NET lo descarga en
  `packaging/linux/build-linux.sh`); acá no se descarga nada en el script
  de empaquetado, lo provee el entorno o CI. `appimagetool` 1.9 además
  aborta si falta `desktop-file-validate` en PATH (paquete
  `desktop-file-utils`); si la generación falla, el script avisa y deja
  solo el tar.gz salvo `--require-appimage`. Su reproducibilidad es
  parcial: mtimes normalizados y `SOURCE_DATE_EPOCH` exportado, sin
  garantía bit a bit.
- **Textos completos de licencias de terceros** (cerrado en vía V,
  2026-12-31): wgpu-native MIT+Apache-2.0 del tag v29.0.1.1 y
  WebView2Loader BSD-3-Clause del NuGet 1.0.2903.40 están
  vendorizados en `blood/tools/licenses/` con SHA-256 en cada NOTICE
  y viajan en `licenses/` del portable (`full-text` en `VERSION`);
  `--strict-licenses`/`-StrictLicenses` pasa en verde y
  `docs/ci/package-blood.yml` ya lo exige. Al subir esas versiones,
  re-vendorizar los textos del tag/paquete nuevo.
- **`wgpu_native.dll` en Windows**: no se empaqueta hasta verificar con
  `dumpbin /dependents` sobre un `bluestar.exe` real si el binario la
  importa dinámicamente, estáticamente o no la necesita; el portable
  Windows lo marca `wgpu_dll=not-packaged-pending-dumpbin` en `VERSION`.
  Ídem el nombre/formato de staticlib que espera el linker de Blood en
  Windows (`.lib` MSVC vs `.a` GNU): se depositan ambos nombres y falta
  el link real que lo confirme.
- **Copia plana en `blood/native/`**: fallback mientras `package.blood`
  declare `lib_dirs: ["native"]` sin subdir por target; el layout
  canónico ya es `blood/native/<target>/` y el marcador
  `.depotdownloader_mod.target` evita pisadas silenciosas entre targets.
- **Secretos/claves de backend**: el .NET inyecta `bluestar.dat` cifrado en
  la build; el portable Blood no incluye claves empaquetadas.
