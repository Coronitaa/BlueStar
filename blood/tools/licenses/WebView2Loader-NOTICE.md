# WebView2Loader.dll — aviso de licencia (texto completo pendiente)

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
- Licencia de redistribución: **BSD-3-Clause** (Microsoft), según
  consta en `docs/WEBVIEW2_BRIDGE.md`.

## Brecha conocida

En este repositorio todavía no está vendorizado el texto completo
BSD-3-Clause con el aviso de copyright de Microsoft tal como lo
distribuye el paquete NuGet. Este archivo es solo una referencia
honesta, **no** el texto de la licencia: no inventarlo ni copiar el
de otro proyecto.

Para cerrar la brecha: `build-webview-native.ps1` ya busca un archivo
`LICENSE*` en la raíz del paquete NuGet extraído y, si existe, lo
deja en `blood/native/webview/vendor/LICENSE-WebView2Loader.txt`;
el packaging lo copia a `licenses/` del portable cuando está. Si el
paquete no trae texto, hay que vendorizar el oficial en
`blood/tools/licenses/WebView2Loader/` (los scripts también buscan
ahí). Con `-StrictLicenses` el packaging Windows falla mientras solo
viaje este aviso.
