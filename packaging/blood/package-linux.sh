#!/bin/sh
# Empaqueta BlueStar (Blood) portable para Linux: tar.gz (+ AppImage opcional).
#
# Layout de referencia: packaging/linux/build-linux.sh (.NET) producía
# BlueStar-v<ver>-linux-<arch>.tar.gz y .AppImage con el binario
# self-contained, AppRun, .desktop e icono. Acá el contenido es el binario
# Blood + el motor Rust como sidecar (DepotDownloaderMod) y su librería FFI,
# con licencias (GPL-3, wgpu-native), README de uso y checksums SHA-256.
#
# Orden de build (importa): el binario Blood linkea la staticlib del motor
# (`depotdownloader_mod`, ver blood/package.blood), así que el motor se
# compila/deposita ANTES que `blood build`:
#   1. cargo build del motor (si --engine-src) o artefactos ya compilados.
#   2. Depósito de libdepotdownloader_mod.a en blood/native/linux-<arch>/
#      y, como fallback honesto, copia plana en blood/native/ (hoy
#      package.blood declara lib_dirs: ["native"] sin subdir por target;
#      el marcador blood/native/.depotdownloader_mod.target dice qué
#      target es la copia plana). Sin staticlib y sin --blood-bin, el
#      script falla temprano: un árbol limpio no linkea sin el motor.
#   3. blood build.
#   4. Stage del portable: sidecar, FFI .so, wgpu, licencias, checksums.
#
# Uso:
#   packaging/blood/package-linux.sh [opciones]
#     --arch x64|arm64      Arquitectura destino (default: la del host).
#     --version X.Y.Z       Default: version de blood/package.blood.
#     --out DIR             Default: <repo>/dist/blood
#     --blood-bin PATH      Binario Blood ya compilado (saltea `blood build`
#                           y el requisito de staticlib del motor).
#     --engine-bin PATH     Sidecar DepotDownloaderMod ya compilado.
#     --engine-src DIR      Fuente Rust del motor (rust/ de DepotDownloaderMod);
#                           se compila con cargo --release --locked ANTES
#                           que Blood y deposita la staticlib por target.
#     --engine-lib PATH     Librería FFI ya compilada (.so); con --engine-src
#                           se toma del target/ de cargo si existe.
#     --engine-static-lib PATH
#                           Staticlib del motor ya compilada
#                           (libdepotdownloader_mod.a) para depositar en
#                           blood/native/linux-<arch>/ antes de blood build.
#     --engine-license PATH Licencia GPL-3 del motor (default: LICENSE de
#                           --engine-src, o el LICENSE de este repo con aviso).
#     --wgpu-license-dir DIR
#                           Textos MIT/Apache de wgpu-native si están ahí.
#     --no-engine           Empaquetar sin motor (descargas de depots no van;
#                           igual hace falta la staticlib para linkear Blood
#                           salvo que se pase --blood-bin).
#     --appimage            Además generar .AppImage (requiere appimagetool
#                           en PATH o $APPIMAGETOOL; si falta, avisa y sigue).
#     --require-appimage    Como --appimage pero falla si no se puede generar.
#     --strict-licenses     Falla si alguna licencia de terceros viaja solo
#                           como aviso sin texto completo (ver
#                           blood/tools/licenses/README.md).
#     --require-wgpu        Falla si libwgpu_native.so no se empaqueta en
#                           lib/ (CI: un portable sin wgpu sale con la GUI
#                           degradada y no debe pasar en silencio).
#     --dry-run             Muestra el plan (orden, rutas, licencias) sin
#                           compilar ni escribir nada.
#
# Entorno: BLOOD (binario blood, default: blood en PATH), BLOOD_HOME,
# CARGO (default: cargo en PATH), CARGO_TARGET (triple opcional para
# cargo --target), WGPU_LIB, WGPU_LICENSE_DIR, SOURCE_DATE_EPOCH
# (reproducibilidad: mtimes del stage/tar/AppImage; default 0).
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
engine_static=""
engine_license_opt=""
wgpu_license_dir=${WGPU_LICENSE_DIR:-}
no_engine=0
want_appimage=0
require_appimage=0
strict_licenses=0
require_wgpu=0
dry_run=0

while [ $# -gt 0 ]; do
  case "$1" in
    --arch) arch=$2; shift 2 ;;
    --version) version=$2; shift 2 ;;
    --out) out=$2; shift 2 ;;
    --blood-bin) blood_bin=$2; shift 2 ;;
    --engine-bin) engine_bin=$2; shift 2 ;;
    --engine-src) engine_src=$2; shift 2 ;;
    --engine-lib) engine_lib=$2; shift 2 ;;
    --engine-static-lib) engine_static=$2; shift 2 ;;
    --engine-license) engine_license_opt=$2; shift 2 ;;
    --wgpu-license-dir) wgpu_license_dir=$2; shift 2 ;;
    --no-engine) no_engine=1; shift ;;
    --appimage) want_appimage=1; shift ;;
    --require-appimage) want_appimage=1; require_appimage=1; shift ;;
    --strict-licenses) strict_licenses=1; shift ;;
    --require-wgpu) require_wgpu=1; shift ;;
    --dry-run) dry_run=1; shift ;;
    -h|--help) sed -n '2,62p' "$0"; exit 0 ;;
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
target="linux-$arch"
native_dir="$repo/blood/native"
native_target_dir="$native_dir/$target"
licenses_dir="$repo/blood/tools/licenses"

epoch=${SOURCE_DATE_EPOCH:-0}
case "$epoch" in
  ''|*[!0-9]*) echo "SOURCE_DATE_EPOCH no numérico: $epoch" >&2; exit 2 ;;
esac
SOURCE_DATE_EPOCH=$epoch
export SOURCE_DATE_EPOCH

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
if [ "$arch" != "$host_arch" ] && { [ -z "$blood_bin" ] || { [ "$no_engine" -eq 0 ] && [ -z "$engine_bin" ] && [ -z "$engine_src" ]; }; }; then
  echo "arch $arch != host $host_arch: pasá --blood-bin/--engine-bin precompilados o corré en un host $arch" >&2
  exit 1
fi

stem="BlueStar-v$version-blood-linux-$arch"

if [ "$dry_run" -eq 1 ]; then
  echo "[dry-run] target=$target stem=$stem out=$out SOURCE_DATE_EPOCH=$epoch"
  if [ -n "$engine_src" ]; then
    echo "[dry-run] 1. cargo build --release --locked${CARGO_TARGET:+ --target $CARGO_TARGET} en $engine_src"
  elif [ "$no_engine" -eq 0 ]; then
    echo "[dry-run] 1. motor precompilado: ${engine_bin:-<falta --engine-bin>}"
  else
    echo "[dry-run] 1. sin motor (--no-engine)"
  fi
  if [ -n "$blood_bin" ]; then
    echo "[dry-run] 2. blood precompilado: $blood_bin (sin requisito de staticlib)"
  else
    echo "[dry-run] 2. depositar libdepotdownloader_mod.a en $native_target_dir/ (+ copia plana $native_dir/ con marcador) desde ${engine_static:-${engine_src:-<existente en native/>}}"
    echo "[dry-run] 3. blood build bluestar.main --release (después del motor)"
  fi
  echo "[dry-run] 4. stage: bluestar, DepotDownloaderMod, lib/ FFI+wgpu${require_wgpu:+ (require_wgpu=$require_wgpu)}, LICENSE, LICENSE-DepotDownloaderMod (si hay motor), LICENSE-wgpu-native.md (+ textos en licenses/ si se encuentran), README, VERSION, SHA256SUMS"
  echo "[dry-run] 5. $out/$stem.tar.gz reproducible (sort, owner 0, mtime @$epoch, gzip -n) + .sha256 + SHA256SUMS de esta corrida"
  [ "$want_appimage" -eq 0 ] || echo "[dry-run] 6. AppImage con appimagetool (SOURCE_DATE_EPOCH exportado; reproducibilidad bit a bit no garantizada, ver docs/PACKAGING.md)"
  exit 0
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT INT TERM
stage="$work/$stem"
mkdir -p "$stage" "$out"

# --- 1. Motor Rust primero (sidecar + FFI + staticlib) -----------------------
engine_note="sin motor (--no-engine)"
engine_license=""
engine_header=""
if [ -n "$engine_src" ]; then
  cargo_cmd=${CARGO:-cargo}
  command -v "$cargo_cmd" >/dev/null 2>&1 || {
    echo "no se encontró '$cargo_cmd' (definí CARGO o pasá --engine-bin)" >&2; exit 1; }
  echo "==> cargo build --release --locked ($engine_src) [antes que Blood]"
  if [ -n "${CARGO_TARGET:-}" ]; then
    (cd "$engine_src" && "$cargo_cmd" build --release --locked --target "$CARGO_TARGET")
    release_dir="$engine_src/target/$CARGO_TARGET/release"
  else
    (cd "$engine_src" && "$cargo_cmd" build --release --locked)
    release_dir="$engine_src/target/release"
  fi
  [ -n "$engine_bin" ] || engine_bin="$release_dir/DepotDownloaderMod"
  if [ -z "$engine_lib" ] && [ -f "$release_dir/libdepotdownloader_mod.so" ]; then
    engine_lib="$release_dir/libdepotdownloader_mod.so"
  fi
  if [ -z "$engine_static" ] && [ -f "$release_dir/libdepotdownloader_mod.a" ]; then
    engine_static="$release_dir/libdepotdownloader_mod.a"
  fi
  engine_license="$engine_src/LICENSE"
  engine_header="$engine_src/include/depotdownloader_mod.h"
fi

# --- 2. Depósito de la staticlib por target (antes de blood build) ----------
# package.blood linkea `depotdownloader_mod` desde lib_dirs ["native"]
# (plano, sin subdir por target). El layout canónico es
# blood/native/<target>/; la copia plana es el fallback hasta que
# package.blood declare lib_dirs por target, y el marcador evita pisar
# en silencio la staticlib de otro target.
static_src=""
static_origin=""
if [ -n "$engine_static" ] && [ -f "$engine_static" ]; then
  static_src=$engine_static; static_origin="--engine-static-lib/engine-src"
elif [ -f "$native_target_dir/libdepotdownloader_mod.a" ]; then
  static_src="$native_target_dir/libdepotdownloader_mod.a"; static_origin="ya depositada en native/$target"
elif [ -f "$native_dir/libdepotdownloader_mod.a" ]; then
  static_src="$native_dir/libdepotdownloader_mod.a"; static_origin="copia plana preexistente en native/ (target no verificado)"
fi

if [ -z "$blood_bin" ] && [ -z "$static_src" ]; then
  echo "falta libdepotdownloader_mod.a para $target: blood build no linkea en un árbol limpio sin el motor." >&2
  echo "Pasá --engine-src DIR (compila y deposita en blood/native/$target/), --engine-static-lib PATH, o --blood-bin PATH precompilado." >&2
  exit 1
fi
if [ -n "$static_src" ]; then
  mkdir -p "$native_target_dir"
  if [ "$static_src" != "$native_target_dir/libdepotdownloader_mod.a" ]; then
    install -m 644 "$static_src" "$native_target_dir/libdepotdownloader_mod.a"
  fi
  marker="$native_dir/.depotdownloader_mod.target"
  prev_target=""
  [ -f "$marker" ] && prev_target=$(sed -n 's/^target=//p' "$marker" | head -1)
  if [ -n "$prev_target" ] && [ "$prev_target" != "$target" ]; then
    echo "AVISO: la copia plana blood/native/libdepotdownloader_mod.a era de $prev_target; se reemplaza por $target (fallback plano de package.blood)." >&2
  fi
  install -m 644 "$native_target_dir/libdepotdownloader_mod.a" \
    "$native_dir/libdepotdownloader_mod.a"
  {
    echo "target=$target"
    echo "origin=$static_origin"
    echo "sha256=$(sha256sum "$native_target_dir/libdepotdownloader_mod.a" | cut -d' ' -f1)"
  } > "$marker"
  echo "==> staticlib del motor depositada en blood/native/$target/ (+ copia plana con marcador; origen: $static_origin)"
fi

# --- 3. Binario Blood ---------------------------------------------------------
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

# --- 4. Stage del motor + licencia GPL-3 siempre que haya motor --------------
engine_license_src="none"
if [ "$no_engine" -eq 0 ]; then
  [ -n "$engine_bin" ] && [ -f "$engine_bin" ] || {
    echo "falta el motor: pasá --engine-bin, --engine-src o --no-engine" >&2; exit 1; }
  install -m 755 "$engine_bin" "$stage/DepotDownloaderMod"
  engine_note="sidecar DepotDownloaderMod"
  if [ -n "$engine_lib" ] && [ -f "$engine_lib" ]; then
    mkdir -p "$stage/lib"
    install -m 755 "$engine_lib" "$stage/lib/libdepotdownloader_mod.so"
    engine_note="$engine_note + lib/libdepotdownloader_mod.so (FFI)"
    if [ -n "$engine_header" ] && [ -f "$engine_header" ]; then
      mkdir -p "$stage/include"
      install -m 644 "$engine_header" "$stage/include/depotdownloader_mod.h"
    fi
  fi
  # La GPL-3 del motor viaja siempre que el motor se redistribuye,
  # también con --engine-bin precompilado (antes se omitía).
  if [ -n "$engine_license_opt" ] && [ -f "$engine_license_opt" ]; then
    install -m 644 "$engine_license_opt" "$stage/LICENSE-DepotDownloaderMod"
    engine_license_src="--engine-license"
  elif [ -n "$engine_license" ] && [ -f "$engine_license" ]; then
    install -m 644 "$engine_license" "$stage/LICENSE-DepotDownloaderMod"
    engine_license_src="engine-src"
  else
    install -m 644 "$repo/LICENSE" "$stage/LICENSE-DepotDownloaderMod"
    engine_license_src="fallback-repo-license"
    echo "AVISO: sin LICENSE del motor (--engine-src/--engine-license); se empaqueta el texto GPL-3 de este repo como LICENSE-DepotDownloaderMod (el motor es GPL-3.0-or-later). Verificá que coincida con la del binario." >&2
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
wgpu_packaged=0
if [ -n "$wgpu_lib" ] && [ -f "$wgpu_lib" ]; then
  mkdir -p "$stage/lib"
  install -m 755 "$wgpu_lib" "$stage/lib/libwgpu_native.so"
  wgpu_packaged=1
  echo "==> libwgpu_native.so empaquetada desde $wgpu_lib"
else
  echo "AVISO: libwgpu_native.so no empaquetada (ldd no la resolvió fuera del sistema y no hay WGPU_LIB); el portable puede no arrancar sin wgpu-native instalado." >&2
  if [ "$require_wgpu" -eq 1 ]; then
    echo "error: --require-wgpu y libwgpu_native.so no se empaquetó; instalá wgpu-native pineado (blood/tools/build-gui-linux.sh --install-only) o pasá WGPU_LIB." >&2
    exit 1
  fi
fi

# Licencia wgpu-native siempre (el binario la enlaza): aviso de referencia
# + textos completos MIT/Apache si se encuentran; nunca textos inventados.
install -m 644 "$licenses_dir/wgpu-native-NOTICE.md" "$stage/LICENSE-wgpu-native.md"
wgpu_license_state="notice-only"
set -- "$wgpu_license_dir" "$licenses_dir/wgpu-native"
if [ -n "$wgpu_lib" ]; then
  set -- "$@" "$(dirname "$wgpu_lib")/.." "$(dirname "$wgpu_lib")"
fi
for cand_dir in "$@"; do
  [ -n "$cand_dir" ] && [ -d "$cand_dir" ] || continue
  for name in LICENSE-MIT LICENSE-APACHE LICENSE.txt LICENSE; do
    if [ -f "$cand_dir/$name" ]; then
      mkdir -p "$stage/licenses"
      install -m 644 "$cand_dir/$name" "$stage/licenses/wgpu-native-$name"
      wgpu_license_state="full-text"
    fi
  done
  [ "$wgpu_license_state" = "full-text" ] && break
done
if [ "$wgpu_license_state" = "notice-only" ]; then
  echo "AVISO: wgpu-native viaja solo con aviso de licencia (MIT OR Apache-2.0), sin textos completos: brecha documentada en LICENSE-wgpu-native.md." >&2
  if [ "$strict_licenses" -eq 1 ]; then
    echo "error: --strict-licenses y falta el texto completo de wgpu-native." >&2; exit 1
  fi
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
  echo "target=$target"
  echo "blood_toolchain=${blood_version:-unknown}"
  echo "engine=$engine_note"
  echo "engine_license=$engine_license_src"
  echo "wgpu_lib_packaged=$wgpu_packaged"
  echo "wgpu_license=$wgpu_license_state"
  echo "source_date_epoch=$epoch"
} > "$stage/VERSION"

mkdir -p "$stage/share/applications" "$stage/share/icons/hicolor/256x256/apps"
# El .desktop declara x-scheme-handler/nxm y /bluestar; %u (una sola
# URL) para que el link llegue como único argv[1] al handler del entry.
sed -e 's/^Exec=.*/Exec=bluestar %u/' "$repo/packaging/linux/bluestar.desktop" \
  > "$stage/share/applications/bluestar.desktop"
if [ -f "$repo/src/BlueStar.App/Assets/bluestar.png" ]; then
  install -m 644 "$repo/src/BlueStar.App/Assets/bluestar.png" \
    "$stage/share/icons/hicolor/256x256/apps/bluestar.png"
fi

# Checksums internos (sobre el contenido, antes de comprimir). Orden
# determinista por ruta; rutas con ./ para que `sha256sum -c` funcione
# dentro de la carpeta descomprimida.
(cd "$stage" && find . -type f ! -name SHA256SUMS -print0 | LC_ALL=C sort -z \
  | xargs -0 sha256sum > SHA256SUMS)

# Reproducibilidad: mtimes del stage al epoch (el tar además fuerza
# --mtime; esto cubre el AppDir y cualquier inspección del stage).
find "$stage" -exec touch -h -d "@$epoch" {} +

# --- tar.gz reproducible ------------------------------------------------------
tarball="$out/$stem.tar.gz"
tar --sort=name --owner=0 --group=0 --numeric-owner \
    --mtime="@$epoch" \
    -C "$work" -cf - "$stem" | gzip -n > "$tarball"
(cd "$out" && sha256sum "$stem.tar.gz" > "$stem.tar.gz.sha256")
echo "==> $tarball ($(du -h "$tarball" | cut -f1))"
artifacts="$stem.tar.gz"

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
    find "$appdir" -exec touch -h -d "@$epoch" {} +
    appimage="$out/$stem.AppImage"
    # appimagetool 1.9 falla si falta desktop-file-validate en PATH.
    # SOURCE_DATE_EPOCH va exportado: mksquashfs lo respeta para los
    # mtimes del squashfs; la reproducibilidad bit a bit del AppImage
    # completo no está garantizada (ver docs/PACKAGING.md).
    if ARCH=$appimage_arch APPIMAGE_EXTRACT_AND_RUN=1 \
        "$appimagetool" --no-appstream "$appdir" "$appimage"; then
      chmod 755 "$appimage"
      (cd "$out" && sha256sum "$stem.AppImage" > "$stem.AppImage.sha256")
      echo "==> $appimage ($(du -h "$appimage" | cut -f1))"
      artifacts="$artifacts $stem.AppImage"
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

# SHA256SUMS combinado solo de los artefactos de ESTA corrida (antes
# barría todo $out, incluidos artefactos viejos de otras versiones).
# shellcheck disable=SC2086
(cd "$out" && printf '%s\n' $artifacts | LC_ALL=C sort | xargs sha256sum > SHA256SUMS)
ls -la "$out"
