# BlueStar @VERSION@ — portable (@PLATFORM@, build Blood)

Build portable de la migración a Blood. No requiere instalación ni
privilegios: descomprimí el archivo en cualquier carpeta y ejecutá el
binario desde ahí. Nada se escribe fuera de tu carpeta de datos de
usuario salvo que vos lo pidas.

## Contenido

- `@BIN@` — BlueStar (Blood @BLOOD_VERSION@).
- `@ENGINE@` — motor de depots en Rust (DepotDownloaderMod), usado como
  proceso sidecar para descargas. Debe quedar junto al binario principal.
- `lib/` + `include/` (si están) — librería FFI del motor y su header C,
  para integración en proceso; el uso normal no los necesita.
- `WebView2Loader.dll` (solo Windows, si está) — loader del runtime
  Microsoft Edge WebView2; debe quedar junto al binario principal.
- `LICENSE` — GPL-3.0 (BlueStar). `LICENSE-DepotDownloaderMod` — GPL-3.0
  del motor (viaja siempre que el motor está incluido).
  `LICENSE-wgpu-native.md` — aviso de licencia de wgpu-native
  (MIT OR Apache-2.0) y, en Windows, `LICENSE-WebView2Loader.md` —
  aviso BSD-3-Clause del loader; los textos completos de terceros, si
  están, van en `licenses/`.
- `SHA256SUMS` — checksums SHA-256 de los archivos del paquete.
- `VERSION` — versión, plataforma y procedencia de esta build.

## Uso

```sh
./@BIN@            # abre la GUI (igual que doble clic)
./@BIN@ --gui      # idem, explícito
./@BIN@ cli version --json
./@BIN@ cli doctor --json
./@BIN@ cli        # REPL interactivo
```

En Linux preferí `./run-bluestar.sh <comando>`: además de lo de abajo,
expone las librerías empaquetadas en `lib/` (p. ej. `libwgpu_native.so`)
que el binario necesita para arrancar.

Las descargas resuelven el motor incluido (`@ENGINE@`) junto al
binario principal automáticamente; no hace falta ninguna variable de
entorno. `BLUESTAR_DEPOT_ENGINE` solo sirve para apuntar a otro motor.

## Verificación

El `.sha256` que acompaña al archivo descargado verifica el paquete
completo; `SHA256SUMS` dentro de la carpeta verifica cada archivo:

```sh
sha256sum -c SHA256SUMS
```

## Estado

Build de la migración Blood: GUI y CLI en el mismo binario. La firma
de código todavía no forma parte de este portable (SmartScreen puede
avisar en Windows). Los datos viven en la carpeta de datos de usuario
(`%APPDATA%\BlueStar` en Windows), no junto al ejecutable: el marker
`.portable` todavía no mueve los datos. Ver `docs/PACKAGING.md`.
