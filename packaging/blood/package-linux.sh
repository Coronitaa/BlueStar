#!/bin/sh
# Empaqueta BlueStar (Blood) portable para Linux: tar.gz (+ AppImage opcional).
#
# Layout de referencia: packaging/linux/build-linux.sh (.NET) producía
# BlueStar-v<ver>-linux-<arch>.tar.gz y .AppImage con el binario
# self-contained, AppRun, .desktop e icono. Acá el contenido es el binario
# Blood + el motor Rust como sidecar (DepotDownloaderMod) y su librería FFI,
# con licencia GPL-3, README de uso y checksums SHA-256.
#
# Uso:
#   packaging/blood/package-linux.sh [opciones]
#     --arch x64|arm64      Arquitectura destino (default: la del host).
#     --version X.Y.Z       Default: version de blood/package.blood.
#     --out DIR             Default: <repo>/dist/blood
#     --blood-bin PATH      Binario Blood ya compilado (saltea `blood build`).
#     --engine-bin PATH     Sidecar DepotDownloaderMod ya compilado.
#     --engine-src DIR      Fuente Rust del motor (rust/ de DepotDownloaderMod);
#                           se compila con cargo --release --locked.
#     --engine-lib PATH     Librería FFI ya compilada (.so); con --engine-src
#                           se toma del target/ de cargo si existe.
#     --no-engine           Empaquetar sin motor (descargas de depots no van).
#     --appimage            Además generar .AppImage (requiere appimagetool
#                           en PATH o $APPIMAGETOOL; si falta, avisa y sigue).
#     --require-appimage    Como --appimage pero falla si no se puede generar.
#
# Entorno: BLOOD (binario blood, default: blood en PATH), BLOOD_HOME,
# CARGO (default: cargo en PATH), SOURCE_DATE_EPOCH (reproducibilidad del tar).
set -eu

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repo=$(CDPATH= cd -- "$script_dir/../.." && pwd)

arch=""
version=""
out="$repo/dist/blood"
blood_bin=""
engine_bin=""
engine_src=""
engine_lib=""
no_engine=0
want_appimage=0
require_appimage=0

while [ $# -gt 0 ]; do
  case "$1" in
    --arch) arch=$2; shift 2 ;;
    --version) version=$2; shift 2 ;;
    --out) out=$2; shift 2 ;;
    --blood-bin) blood_bin=$2; shift 2 ;;
    --engine-bin) engine_bin=$2; shift 2 ;;
    --engine-src) engine_src=$2; shift 2 ;;
    --engine-lib) engine_lib=$2; shift 2 ;;
    --no-engine) no_engine=1; shift ;;
    --appimage) want_appimage=1; shift ;;
    --require-appimage) want_appimage=1; require_appimage=1; shift ;;
    -h|--help) sed -n '2,30p' "$0"; exit 0 ;;
    *) echo "opción desconocida: $1" >&2; exit 2 ;;
  esac
done

host_arch=$(uname -m)
case "$host_arch" in
  x86_64) host_arch=x64 ;;
  aarch64|arm64) host_arch=arm64 ;;
esac
[ -n "$arch" ] || arch=$host_arch
case "$arch" in
  x64) appimage_arch=x86_64 ;;
  arm64) appimage_arch=aarch64 ;;
  *) echo "arch no soportada: $arch (x64|arm64)" >&2; exit 2 ;;
esac

if [ -z "$version" ]; then
  version=$(sed -n 's/^[[:space:]]*version:[[:space:]]*"\([^"]*\)".*/\1/p' \
    "$repo/blood/package.blood" | head -1)
  [ -n "$version" ] || { echo "no pude leer version de blood/package.blood" >&2; exit 1; }
fi
blood_version=$(sed -n 's/^[[:space:]]*toolchain:[[:space:]]*"\([^"]*\)".*/\1/p' \
  "$repo/blood/package.blood" | head -1)

# Cross sin binarios precompilados no se finge: arm64 se construye en un
# runner arm64 (ver docs/ci/package-blood.yml) o pasando --blood-bin y
# --engine-bin ya compilados para esa arch.
if [ "$arch" != "$host_arch" ] && { [ -z "$blood_bin" ] || { [ "$no_engine" -eq 0 ] && [ -z "$engine_bin" ]; }; }; then
  echo "arch $arch != host $host_arch: pasá --blood-bin/--engine-bin precompilados o corré en un host $arch" >&2
  exit 1
fi

stem="BlueStar-v$version-blood-linux-$arch"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT INT TERM
stage="$work/$stem"
mkdir -p "$stage" "$out"

# --- Binario Blood -----------------------------------------------------------
if [ -n "$blood_bin" ]; then
  install -m 755 "$blood_bin" "$stage/bluestar"
else
  blood_cmd=${BLOOD:-blood}
  command -v "$blood_cmd" >/dev/null 2>&1 || {
    echo "no se encontró '$blood_cmd' (definí BLOOD o pasá --blood-bin)" >&2; exit 1; }
  echo "==> blood build (bluestar.main, release)"
  (cd "$repo/blood" && "$blood_cmd" build bluestar.main --release -o "$stage/bluestar")
  chmod 755 "$stage/bluestar"
fi

# --- Motor Rust (sidecar + FFI) ----------------------------------------------
engine_note="sin motor (--no-engine)"
if [ "$no_engine" -eq 0 ]; then
  if [ -n "$engine_src" ]; then
    cargo_cmd=${CARGO:-cargo}
    command -v "$cargo_cmd" >/dev/null 2>&1 || {
      echo "no se encontró '$cargo_cmd' (definí CARGO o pasá --engine-bin)" >&2; exit 1; }
    echo "==> cargo build --release --locked ($engine_src)"
    (cd "$engine_src" && "$cargo_cmd" build --release --locked)
    [ -n "$engine_bin" ] || engine_bin="$engine_src/target/release/DepotDownloaderMod"
    if [ -z "$engine_lib" ] && [ -f "$engine_src/target/release/libdepotdownloader_mod.so" ]; then
      engine_lib="$engine_src/target/release/libdepotdownloader_mod.so"
    fi
    engine_license="$engine_src/LICENSE"
    engine_header="$engine_src/include/depotdownloader_mod.h"
  else
    engine_license=""
    engine_header=""
  fi
  [ -n "$engine_bin" ] && [ -f "$engine_bin" ] || {
    echo "falta el motor: pasá --engine-bin, --engine-src o --no-engine" >&2; exit 1; }
  install -m 755 "$engine_bin" "$stage/DepotDownloaderMod"
  engine_note="sidecar DepotDownloaderMod"
  if [ -n "$engine_lib" ] && [ -f "$engine_lib" ]; then
    mkdir -p "$stage/lib"
    install -m 755 "$engine_lib" "$stage/lib/libdepotdownloader_mod.so"
    engine_note="$engine_note + lib/libdepotdownloader_mod.so (FFI)"
    if [ -n "${engine_header:-}" ] && [ -f "$engine_header" ]; then
      mkdir -p "$stage/include"
      install -m 644 "$engine_header" "$stage/include/depotdownloader_mod.h"
    fi
  fi
  if [ -n "${engine_license:-}" ] && [ -f "$engine_license" ]; then
    install -m 644 "$engine_license" "$stage/LICENSE-DepotDownloaderMod"
  fi
fi

# El binario Blood linkea libwgpu_native.so (dep `ui`) con RUNPATH de la
# máquina de build; si ldd lo resuelve fuera de las rutas del sistema, se
# empaqueta en lib/ y los wrappers lo exponen vía LD_LIBRARY_PATH. Sin esto
# el portable no arranca en una máquina sin wgpu-native instalado.
wgpu_lib=${WGPU_LIB:-}
if [ -z "$wgpu_lib" ] && command -v ldd >/dev/null 2>&1; then
  wgpu_lib=$(ldd "$stage/bluestar" 2>/dev/null \
    | sed -n 's/.*libwgpu_native\.so => \([^ ]*\).*/\1/p' | head -1)
  case "$wgpu_lib" in
    /usr/lib/*|/lib/*|"") wgpu_lib="" ;;
  esac
fi
if [ -n "$wgpu_lib" ] && [ -f "$wgpu_lib" ]; then
  mkdir -p "$stage/lib"
  install -m 755 "$wgpu_lib" "$stage/lib/libwgpu_native.so"
  echo "==> libwgpu_native.so empaquetada desde $wgpu_lib"
fi

# Wrapper que apunta el sidecar incluido sin pisar un valor del usuario.
cat > "$stage/run-bluestar.sh" <<'EOF'
#!/bin/sh
# Lanza BlueStar usando el motor de depots incluido en esta carpeta.
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ -z "${BLUESTAR_DEPOT_ENGINE:-}" ] && [ -x "$here/DepotDownloaderMod" ]; then
  BLUESTAR_DEPOT_ENGINE="$here/DepotDownloaderMod"
  export BLUESTAR_DEPOT_ENGINE
fi
if [ -d "$here/lib" ]; then
  LD_LIBRARY_PATH="$here/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
  export LD_LIBRARY_PATH
fi
exec "$here/bluestar" "$@"
EOF
chmod 755 "$stage/run-bluestar.sh"

# --- Licencia, README, metadatos, desktop/icono ------------------------------
install -m 644 "$repo/LICENSE" "$stage/LICENSE"
sed -e "s/@VERSION@/$version/g" \
    -e "s/@PLATFORM@/linux-$arch/g" \
    -e "s/@BLOOD_VERSION@/${blood_version:-?}/g" \
    -e "s/@BIN@/bluestar/g" \
    -e "s/@ENGINE@/DepotDownloaderMod/g" \
    "$script_dir/portable-README.md" > "$stage/README.md"
{
  echo "name=BlueStar"
  echo "version=$version"
  echo "platform=linux-$arch"
  echo "blood_toolchain=${blood_version:-unknown}"
  echo "engine=$engine_note"
  echo "source_date_epoch=${SOURCE_DATE_EPOCH:-0}"
} > "$stage/VERSION"

mkdir -p "$stage/share/applications" "$stage/share/icons/hicolor/256x256/apps"
sed -e 's/^Exec=.*/Exec=bluestar %U/' "$repo/packaging/linux/bluestar.desktop" \
  > "$stage/share/applications/bluestar.desktop"
if [ -f "$repo/src/BlueStar.App/Assets/bluestar.png" ]; then
  install -m 644 "$repo/src/BlueStar.App/Assets/bluestar.png" \
    "$stage/share/icons/hicolor/256x256/apps/bluestar.png"
fi

# Checksums internos (sobre el contenido, antes de comprimir).
(cd "$stage" && find . -type f ! -name SHA256SUMS -print0 | sort -z \
  | xargs -0 sha256sum > SHA256SUMS)

# --- tar.gz reproducible ------------------------------------------------------
tarball="$out/$stem.tar.gz"
tar --sort=name --owner=0 --group=0 --numeric-owner \
    --mtime="@${SOURCE_DATE_EPOCH:-0}" \
    -C "$work" -cf - "$stem" | gzip -n > "$tarball"
(cd "$out" && sha256sum "$stem.tar.gz" > "$stem.tar.gz.sha256")
echo "==> $tarball ($(du -h "$tarball" | cut -f1))"

# --- AppImage (opcional) ------------------------------------------------------
if [ "$want_appimage" -eq 1 ]; then
  appimagetool=${APPIMAGETOOL:-appimagetool}
  if command -v "$appimagetool" >/dev/null 2>&1; then
    appdir="$work/BlueStar.AppDir"
    mkdir -p "$appdir/usr/lib/bluestar"
    cp -R "$stage/." "$appdir/usr/lib/bluestar/"
    cat > "$appdir/AppRun" <<'EOF'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
if [ -z "${BLUESTAR_DEPOT_ENGINE:-}" ] && [ -x "$here/usr/lib/bluestar/DepotDownloaderMod" ]; then
  BLUESTAR_DEPOT_ENGINE="$here/usr/lib/bluestar/DepotDownloaderMod"
  export BLUESTAR_DEPOT_ENGINE
fi
if [ -d "$here/usr/lib/bluestar/lib" ]; then
  LD_LIBRARY_PATH="$here/usr/lib/bluestar/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
  export LD_LIBRARY_PATH
fi
exec "$here/usr/lib/bluestar/bluestar" "$@"
EOF
    chmod 755 "$appdir/AppRun"
    install -m 644 "$stage/share/applications/bluestar.desktop" "$appdir/bluestar.desktop"
    if [ -f "$stage/share/icons/hicolor/256x256/apps/bluestar.png" ]; then
      install -m 644 "$stage/share/icons/hicolor/256x256/apps/bluestar.png" "$appdir/bluestar.png"
    fi
    appimage="$out/$stem.AppImage"
    # appimagetool 1.9 falla si falta desktop-file-validate en PATH.
    if ARCH=$appimage_arch APPIMAGE_EXTRACT_AND_RUN=1 \
        "$appimagetool" --no-appstream "$appdir" "$appimage"; then
      chmod 755 "$appimage"
      (cd "$out" && sha256sum "$stem.AppImage" > "$stem.AppImage.sha256")
      echo "==> $appimage ($(du -h "$appimage" | cut -f1))"
    else
      rm -f "$appimage"
      echo "AVISO: appimagetool falló; queda solo el tar.gz." >&2
      echo "       Revisá que desktop-file-validate y mksquashfs estén en PATH." >&2
      [ "$require_appimage" -eq 0 ] || exit 1
    fi
  else
    echo "AVISO: appimagetool no encontrado; se omite el AppImage." >&2
    echo "       Instalalo o definí APPIMAGETOOL (ver docs/PACKAGING.md)." >&2
    [ "$require_appimage" -eq 0 ] || exit 1
  fi
fi

# SHA256SUMS combinado de todos los artefactos presentes en $out.
(cd "$out" && ls *.tar.gz *.AppImage *.zip 2>/dev/null | sort \
  | xargs -r sha256sum > SHA256SUMS || true)
ls -la "$out"
