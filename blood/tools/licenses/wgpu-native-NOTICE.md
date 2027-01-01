# wgpu-native — aviso de licencia

Este portable incluye o enlaza **wgpu-native** (la dep `ui` de Blood
enlaza `libwgpu_native.so` en Linux; en Windows el binario puede
depender de la DLL equivalente, que todavía no se empaqueta: ver
`docs/PACKAGING.md`).

- Componente: wgpu-native, proyecto `gfx-rs/wgpu-native`
  (https://github.com/gfx-rs/wgpu-native).
- Versión fijada para el build Linux: **v29.0.1.1**
  (`blood/tools/build-gui-linux.sh`, asset
  `wgpu-linux-x86_64-release.zip` con SHA-256 verificado ahí).
- Licencia: **MIT OR Apache-2.0** (doble licencia, a elección de
  quien redistribuye).

## Textos completos vendorizados (vía V, 2026-12-31)

El zip de release de wgpu-native v29.0.1.1 no incluye archivos de
licencia, así que los textos oficiales del tag se vendorizaron en
`blood/tools/licenses/wgpu-native/` (contenido intacto, renombrados
de `LICENSE.MIT`/`LICENSE.APACHE` upstream a los nombres que buscan
los scripts):

- `LICENSE-MIT` — SHA-256
  `c7fea58d1cfe49634cd92e54fc10a9d871f4b275321a4cd8c09e449122caaeb4`
  (https://raw.githubusercontent.com/gfx-rs/wgpu-native/v29.0.1.1/LICENSE.MIT)
- `LICENSE-APACHE` — SHA-256
  `a6cba85bc92e0cff7a450b1d873c0eaa2e9fc96bf472df0247a26bec77bf3ff9`
  (https://raw.githubusercontent.com/gfx-rs/wgpu-native/v29.0.1.1/LICENSE.APACHE)

El packaging los copia a `licenses/` del portable y marca el
componente `full-text`; con `--strict-licenses` / `-StrictLicenses`
ya no falla por wgpu-native. Al subir la versión fijada, re-descargar
ambos textos del tag nuevo y actualizar estos hashes.
