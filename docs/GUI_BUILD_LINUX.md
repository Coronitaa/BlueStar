# Build GUI en Linux (Blood + wgpu-native)

Cómo compilar el binario GUI Blood en Linux y por qué el wrapper
`BLOOD_CC` con `-I` a un wgpu desempaquetado en `$HOME` **no** funciona
en este repo, aunque sí funciona dentro del repo de Blood.

## TL;DR

```sh
blood/tools/build-gui-linux.sh                 # fetch pineado + install + build
blood/tools/build-gui-linux.sh --headless-png blood/build/home.png --frames 2
blood/tools/build-gui-linux.sh --bundle dist/bluestar-gui-linux
blood/tools/build-gui-linux.sh --install-only   # solo fetch+install (CI)
```

El script descarga wgpu-native **v29.0.1.1** para la arquitectura
del host (`wgpu-linux-x86_64-release.zip` o
`wgpu-linux-aarch64-release.zip`), verifica su sha256
(x86_64 `95a4d90c071005a98d03eab348beaa6b07e16eb00d1dcdb9f8348f75eb97ec5a`,
aarch64 `015fcdf1dbae82e614a783cc38017e5399ae0927a889fe9b69c9b664bc61b47a`
pineado en la vía BA el 2027-01-02; el release no publica checksum
oficial, son pines verificados descargando el asset), instala
`include/webgpu/{webgpu,wgpu}.h` y
`lib/libwgpu_native.so` en `/usr/local` (sudo solo si hace falta, y
solo reinstala lo que cambió) y compila el entry GUI definitivo
(`bluestar.gui.main.main`) a `blood/build/bluestar-gui`, sin wrapper.

La CI (`docs/ci/blood-migration.yml` y `package-blood.yml`, vía BA,
sin activar) usa el mismo pin con `--install-only` antes de compilar
y el smoke de empaquetado exige `wgpu_lib_packaged=1` +
`lib/libwgpu_native.so` + DT_NEEDED en el binario.

Requisitos de build: clang ≥ 19 y los dev packages de Wayland, XCB,
xkbcommon, FreeType, HarfBuzz y Fontconfig. Requisitos de runtime:
driver Vulkan real (o lavapipe para headless, ver abajo) y las libs
anteriores. Sin headers wgpu el build igual pasa pero `ui.run`
devuelve 2: el renderer queda compilado fuera.

## Diagnóstico: confinamiento de paquetes externos

En este repo `ui` llega como dependencia **fetched y pineada por hash**
(`blood/package.blood`: `Dep { name: "ui", source: .Blood,
allow_ffi: true, allow_callbacks: [...] }`; `blood/package.lock` lo
fija a un commit). Para paquetes externos con `allow_ffi`, Blood
confina la compilación nativa: todo `-I` y todo header del depfile
debe resolver **dentro de la raíz del paquete** o en un **árbol de
sistema** (`/usr/include`, `/usr/local/include`, `/opt/homebrew/include`,
el prefijo de clang). En el código upstream: `np_check_external_search_dir`
y el chequeo de depfiles en `compiler/emit/native/probe/external.blood`,
las raíces de sistema en `np_system_header_roots`
(`compiler/emit/native/probe/paths.blood`) y la misma allowlist para
flags de manifiesto en `pkg_system_dir`
(`compiler/drive_core/workspace/manifest/parse.blood`).

Por eso un wrapper tipo

```sh
exec clang -DUI_LINUX_HAS_WGPU=1 -I"$HOME/.../wgpu-native/include" \
     -L"$HOME/.../wgpu-native/lib" -Wl,-rpath,"$HOME/.../wgpu-native/lib" "$@"
```

falla acá con «webgpu.h is outside package root»: el `-I` apunta fuera
de la raíz del paquete `ui` fetched y fuera de todo árbol de sistema.
No es un tema de `caps`/`grants`/`allow_ffi` (ya están declarados) ni
se arregla vendorizando wgpu en este repo: la raíz que confina es la
del paquete `ui`, no la nuestra.

Dentro del repo de Blood el mismo wrapper funciona porque ahí `ui` es
un **miembro local del workspace** (confiable, no externo) y el
confinamiento no aplica. La receta del wrapper en `pkg/ui/README.md`
vale para ese caso; para un proyecto que consume `ui` como dependencia
fetched, la vía soportada es la que el propio `package.blood` de `ui`
ya declara para Linux:

```blood
linux: Link {
    c_flags: ["-std=c23", "-I/usr/include/freetype2", "-I/usr/include/harfbuzz", "-I/usr/local/include"]
    libs: ["optional=wgpu_native", ...]
    ld_flags: ["-L/usr/local/lib", "-Wl,-rpath,/usr/local/lib"]
}
```

y el renderer se auto-activa por `__has_include(<webgpu/webgpu.h>)`
(`pkg/ui/linux/ui_linux.h`), sin necesidad de `-DUI_LINUX_HAS_WGPU=1`.
O sea: wgpu-native instalado en `/usr/local` (o `/usr`) es el mecanismo
correcto; no hace falta tocar `package.blood`/`package.lock` ni
vendorizar el `.so` de 9,3 MB en el repo (la `.a` estática del zip
pesa 51 MB y no se usa).

## Headless (PNG sin display)

El shell nativo parsea `--headless-render <png> --frames N` de argv por
su cuenta, así que cualquier entry `ui.run` lo soporta sin código extra.
Necesita un ICD Vulkan: driver real o lavapipe por software vía
`VK_DRIVER_FILES=<icd.json>`. Sin ICD, exit 2 y sin PNG.

## Empaquetado

El binario queda con `RUNPATH=/usr/local/lib` y
`NEEDED libwgpu_native.so` (más wayland-client, xkbcommon, xcb,
harfbuzz, fontconfig, freetype). Para distribuir sin exigir wgpu en
`/usr/local`: `--bundle DIR` copia binario + `libwgpu_native.so` y, si
hay `patchelf`, deja `rpath=$ORIGIN`; sin patchelf hay que lanzar con
`LD_LIBRARY_PATH=DIR`. wgpu-native es MIT/Apache-2.0: el bundle debe
incluir sus avisos de licencia. Las demás libs se asumen del sistema
del usuario (son las mismas que pide cualquier app Wayland/X11).

## Evidencia (VM, 2026-12-31)

```sh
export BLOOD_TOOLCHAIN=local BLOOD_HOME=~/workspace/work/bluestar-blood/toolchain \
  BLOOD_CACHE_DIR=~/workspace/work/bluestar-blood/cache TMPDIR=~/workspace/work/bluestar-blood/tmp \
  BLOOD_BIN=~/workspace/work/bluestar-blood/toolchain/toolchains/v0.0.28/blood \
  WGPU_ZIP=~/workspace/work/bluestar-blood/track-gui/wgpu-native/wgpu-linux-x86_64-release.zip \
  VK_DRIVER_FILES=~/workspace/work/bluestar-blood/track-gui/headless-render/lvp_icd.json
blood/tools/build-gui-linux.sh --headless-png blood/build/home-headless.png --frames 2
```

- sha256 del zip OK; headers + `.so` instalados en `/usr/local`.
- `ok: built bluestar.gui_spike.home.main`, 83 s wall (caché nativa
  parcialmente fría, VM compartida); binario ELF x86-64 PIE stripped,
  1.303.008 bytes, `RUNPATH=/usr/local/lib`.
- PNG headless con lavapipe: exit 0, 2360×1520 RGBA, 285.868 bytes,
  sha256 `116673645d6e7de038217daf0e253ac6d161227dfb7257e328e6195b51b18da0`;
  inspección visual: Home real del spike (sidebar, grilla de 12
  instancias, badges de estado, foco en Spacewar).
- Segunda corrida idempotente («up to date» ×3, build cacheado 18 s) y
  `--bundle` probado: el bundle renderiza el mismo PNG con
  `LD_LIBRARY_PATH` (sin patchelf en la VM).

## Brechas

- **arm64 Linux**: el asset aarch64 de wgpu-native v29.0.1.1 ya
  está pineado con su sha256 (vía BA) y los jobs Linux de
  `docs/ci/` lo instalan con `--install-only`; falta probarlo en
  hardware/CI arm64 real, el resto del mecanismo (`/usr/local`) es
  igual. Otras arches siguen rechazadas sin pin.
- **Windows**: si el binario importa `wgpu_native.dll`
  dinámicamente, estáticamente o no la necesita está sin
  verificar hasta correr `dumpbin /dependents` sobre un
  `bluestar.exe` real (ver `docs/PACKAGING.md`); no afirmar
  ninguna de las dos cosas antes de esa prueba.
- **Distribución**: falta decidir formato final (tarball con bundle
  `$ORIGIN` + licencias, AppImage, paquete de distro) y si se exige
  wgpu del sistema o se shippea el `.so` pineado.
- La receta del wrapper en el README upstream de `ui` no aclara que no
  sirve para consumidores fetched; vale reportarlo upstream algún día
  (sin issue por ahora).
