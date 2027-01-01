# WebView2Loader.dll — aviso de licencia

Este portable Windows incluye **WebView2Loader.dll**, el loader del
runtime Microsoft Edge WebView2, junto a `bluestar.exe` (el shim
`blood/native/webview/bs_webview_windows.c` lo carga dinámicamente;
sin él o sin runtime WebView2 instalado, el puente degrada a no
disponible).

- Componente: WebView2Loader.dll, de Microsoft.
- Origen fijado: paquete NuGet `Microsoft.Web.WebView2` **1.0.2903.40**
  (`blood/tools/build-webview-native.ps1` lo extrae a
  `blood/native/webview/vendor/<arch>/`, gitignored; el packaging lo
  copia desde ahí o desde `-WebView2Loader`).
- Licencia de redistribución: **BSD-3-Clause** (Microsoft).

## Texto completo vendorizado (vía V, 2026-12-31)

El paquete NuGet oficial trae el texto completo en su raíz
(`LICENSE.txt`, declarado en el nuspec). Se vendorizó sin modificar
en `blood/tools/licenses/WebView2Loader/LICENSE.txt`:

- SHA-256 `0af8f1b807512aae39c2ac1aa4d0cae65cabecb6fd554b8439a5162a0d6eca55`
- Fuente: `microsoft.web.webview2.1.0.2903.40.nupkg` de
  https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.2903.40/
  (SHA-256 del paquete
  `ef128016dd1e51c59178c827ed5b8aa3322c57afa8675d930f8109505542ad74`)

El packaging lo copia a `licenses/` del portable y marca el
componente `full-text`; con `-StrictLicenses` ya no falla por
WebView2Loader. Al subir la versión del NuGet, re-extraer el
`LICENSE.txt` del paquete nuevo y actualizar estos hashes.
