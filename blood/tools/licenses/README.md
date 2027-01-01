# Licencias de terceros (packaging Blood)

Avisos que los scripts de `packaging/blood/` copian **siempre** a cada
portable, junto a los textos completos cuando están disponibles:

| Componente | Licencia | Qué viaja hoy |
|---|---|---|
| DepotDownloaderMod (motor Rust, sidecar + FFI) | GPL-3.0-or-later | Texto completo en `LICENSE-DepotDownloaderMod`: sale de `--engine-src`/`-EngineSrc` (`rust/LICENSE`), de `--engine-license`/`-EngineLicense`, o como fallback del `LICENSE` GPL-3 de este repo (con aviso en la salida y en `VERSION`). Viaja también con `--engine-bin`/`-EngineBin`; solo se omite con `--no-engine`/`-NoEngine`, cuando el motor no se redistribuye. |
| wgpu-native (dep `ui`) | MIT OR Apache-2.0 | `LICENSE-wgpu-native.md` (aviso) + textos completos MIT y Apache-2.0 vendorizados en `blood/tools/licenses/wgpu-native/` (vía V, del tag v29.0.1.1; hashes en el NOTICE), copiados a `licenses/` del portable. |
| WebView2Loader.dll (solo Windows) | BSD-3-Clause (Microsoft) | `LICENSE-WebView2Loader.md` (aviso) + texto completo vendorizado en `blood/tools/licenses/WebView2Loader/LICENSE.txt` (vía V, del NuGet 1.0.2903.40; hashes en el NOTICE), copiado a `licenses/` del portable. |

Regla: ningún texto de licencia se inventa ni se copia de otro
proyecto: se descarga de la fuente oficial de la versión fijada y se
registra su SHA-256 en el NOTICE. Con los textos vendorizados,
`--strict-licenses` / `-StrictLicenses` pasa en verde; si en el
futuro falta un texto (p. ej. al subir una versión sin re-vendorizar),
viaja solo el aviso, `VERSION` lo marca `notice-only` y strict lo
vuelve error.
