# Licencias de terceros (packaging Blood)

Avisos que los scripts de `packaging/blood/` copian **siempre** a cada
portable, junto a los textos completos cuando están disponibles:

| Componente | Licencia | Qué viaja hoy |
|---|---|---|
| DepotDownloaderMod (motor Rust, sidecar + FFI) | GPL-3.0-or-later | Texto completo en `LICENSE-DepotDownloaderMod`: sale de `--engine-src`/`-EngineSrc` (`rust/LICENSE`), de `--engine-license`/`-EngineLicense`, o como fallback del `LICENSE` GPL-3 de este repo (con aviso en la salida y en `VERSION`). Viaja también con `--engine-bin`/`-EngineBin`; solo se omite con `--no-engine`/`-NoEngine`, cuando el motor no se redistribuye. |
| wgpu-native (dep `ui`) | MIT OR Apache-2.0 | `LICENSE-wgpu-native.md` (aviso/referencia, ver brecha en el archivo) + textos completos en `licenses/` si se encuentran en `blood/tools/licenses/wgpu-native/`, `$WGPU_LICENSE_DIR`/`-WgpuLicenseDir` o junto a la librería. |
| WebView2Loader.dll (solo Windows) | BSD-3-Clause (Microsoft) | `LICENSE-WebView2Loader.md` (aviso/referencia) + texto completo en `licenses/` si el vendor del NuGet o `blood/tools/licenses/WebView2Loader/` lo trae. |

Regla: ningún texto de licencia se inventa ni se copia de otro
proyecto. Si falta el texto completo con su copyright, viaja el aviso
de referencia y el packaging lo dice en voz alta (`VERSION` lo marca
como `notice-only`); `--strict-licenses` / `-StrictLicenses` lo vuelve
error para releases que exijan textos completos.
