# wgpu-native — aviso de licencia (texto completo pendiente)

Este portable incluye o enlaza **wgpu-native** (la dep `ui` de Blood
enlaza `libwgpu_native.so` en Linux; en Windows el binario puede
depender de la DLL equivalente, que todavía no se empaqueta: ver
`docs/PACKAGING.md`).

- Componente: wgpu-native, proyecto `gfx-rs/wgpu-native`
  (https://github.com/gfx-rs/wgpu-native).
- Versión fijada para el build Linux: **v29.0.1.1**
  (`blood/tools/build-gui-linux.sh`, asset
  `wgpu-linux-x86_64-release.zip` con SHA-256 verificado ahí).
- Licencia declarada por el proyecto: **MIT OR Apache-2.0** (doble
  licencia, a elección de quien redistribuye), según consta en
  `blood/tools/build-gui-linux.sh`.

## Brecha conocida

El zip de release de wgpu-native v29.0.1.1 **no incluye archivos de
licencia** (verificado listando su contenido: solo `include/`, `lib/`
y `wgpu-native-meta/`), y en este repositorio todavía no están
vendorizados los textos completos MIT y Apache-2.0 con el aviso de
copyright de los autores de wgpu. Este archivo es solo una referencia
honesta, **no** el texto de la licencia: no inventar ni copiar textos
de otros proyectos (el aviso de copyright es específico de wgpu).

Para cerrar la brecha: descargar `LICENSE-MIT` y `LICENSE-APACHE` del
tag correspondiente de `gfx-rs/wgpu-native`, dejarlos en
`blood/tools/licenses/wgpu-native/` y verificar que el packaging los
copia a `licenses/` del portable (los scripts ya buscan ahí, en
`$WGPU_LICENSE_DIR` / `-WgpuLicenseDir` y junto a la librería
empaquetada; con `--strict-licenses` / `-StrictLicenses` el packaging
falla mientras solo viaje este aviso).
