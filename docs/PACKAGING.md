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
| `DepotDownloaderMod` / `.exe` | Motor Rust como proceso sidecar de descargas; debe quedar junto al binario principal. Se activa con `BLUESTAR_DEPOT_ENGINE` apuntando a él (en Linux, `run-bluestar.sh` lo hace). |
| `lib/libdepotdownloader_mod.so` / `lib/depotdownloader_mod.dll` + `include/depotdownloader_mod.h` | Librería FFI del motor y su header C, si la build del motor la produjo. Para integración en proceso; el uso normal no la necesita. |
| `LICENSE` | GPL-3.0 de BlueStar. |
| `LICENSE-DepotDownloaderMod` | Licencia del motor Rust (GPL-3.0-or-later), si se empaquetó desde su fuente. |
| `README.md` | Uso y verificación (desde `packaging/blood/portable-README.md`). |
| `VERSION` | Versión, plataforma, toolchain y motor incluido. |
| `SHA256SUMS` | SHA-256 de cada archivo del paquete. |
| `share/applications/bluestar.desktop`, icono | Solo Linux (tar.gz/AppImage). |
| `.portable` | Solo Windows; mismo marcador que el zip .NET. |

Cada artefacto lleva además un `.sha256` hermano y un `SHA256SUMS`
combinado en la carpeta de salida.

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
reproducible (`--sort=name`, owner 0, mtime `SOURCE_DATE_EPOCH`, `gzip -n`) y,
si se pidió y hay `appimagetool`, el `.AppImage` con el mismo contenido bajo
`usr/lib/bluestar/` (mismo layout que el AppImage .NET). Sin `appimagetool`
el script avisa y sigue solo con el tar.gz; `--require-appimage` lo vuelve
error. La arch destino debe coincidir con el host salvo que se pasen
binarios precompilados: arm64 se construye en un runner arm64, no se finge
cross en x64.

Windows x64 (zip portable), en Windows o CI `windows-latest`:

```powershell
pwsh packaging/blood/package-windows.ps1 -EngineSrc ..\DepotDownloaderMod\rust
```

Salida: `BlueStar-v<ver>-blood-win-x64-portable.zip`. El script acepta
`-Arch arm64` pero avisa: Windows arm64 es solo cross/ABI-check en Blood
0.x y no es target de entrega.

CI: `docs/ci/package-blood.yml` define la matriz (linux-x64, linux-arm64,
windows-x64) que compila Blood + motor y sube los portables como
artefactos. Está **sin activar**: vive en `docs/ci/` y no toca
`.github/workflows/`; activarlo es decisión de Valen.

## Qué falta (brechas)

- **Instalador Windows (Inno Setup) y MSIX**: el .NET los genera con
  `installer.iss` y `src/BlueStar.Package/`; para Blood todavía no hay
  equivalente. El portable zip es hoy la única vía Windows.
- **Firma de código**: sin firmar en todas las plataformas (el .NET firma
  con certificado propio en `build-release.ps1`). SmartScreen/Gatekeeper
  van a avisar hasta que haya certificado y firma en CI.
- **GUI wgpu**: el portable trae el binario Blood actual (CLI y spike de
  GUI según el estado de la migración); no es todavía la app gráfica
  completa del .NET.
- **Dependencias nativas Linux**: el binario Blood linkea dinámicamente
  `libwgpu_native.so` (dep `ui`, con RUNPATH de la máquina de build) y
  libs del sistema (wayland-client, xkbcommon, xcb, harfbuzz, fontconfig,
  freetype). El script empaqueta `libwgpu_native.so` en `lib/` cuando
  `ldd` lo resuelve fuera de las rutas del sistema (o con `$WGPU_LIB`) y
  `run-bluestar.sh`/AppRun lo exponen vía `LD_LIBRARY_PATH`; ejecutar
  `./bluestar` directo sin wgpu instalado puede fallar al cargar. El resto
  de libs se asumen del sistema: no hay bundle completo tipo AppImage
  linuxdeploy todavía, y en CI hay que proveer wgpu-native para compilar
  y empaquetar.
- **CI sin activar**: el workflow de empaquetado está en `docs/ci/`
  pendiente de aprobación; hasta entonces los artefactos se generan a mano
  con los scripts de `packaging/blood/`. Tampoco publica releases: solo
  sube artefactos del run.
- **AppImage**: depende de `appimagetool` externo (el .NET lo descarga en
  `packaging/linux/build-linux.sh`); acá no se descarga nada en el script
  de empaquetado, lo provee el entorno o CI. `appimagetool` 1.9 además
  aborta si falta `desktop-file-validate` en PATH (paquete
  `desktop-file-utils`); si la generación falla, el script avisa y deja
  solo el tar.gz salvo `--require-appimage`.
- **Secretos/claves de backend**: el .NET inyecta `bluestar.dat` cifrado en
  la build; el portable Blood no incluye claves empaquetadas.
