#!/bin/sh
# Build the BlueStar Blood GUI on Linux against wgpu-native v29.
#
# Why /usr/local and not a BLOOD_CC wrapper with -I$HOME/...:
# `ui` reaches this repo as a fetched, hash-pinned external package
# (blood/package.lock, allow_ffi). Blood confines external native
# packages: every include dir / depfile header must resolve inside the
# package root or in a system header tree (/usr/include,
# /usr/local/include, /opt/homebrew/include, the clang prefix).
# A wrapper adding -I to an unpacked wgpu under $HOME is therefore
# refused ("... resolves outside package root"). The same wrapper works
# inside the Blood repo only because there `ui` is a trusted workspace
# member, not an external package.
#
# The supported route is the one ui's own package.blood already
# declares for Linux: -I/usr/local/include, -L/usr/local/lib and
# -Wl,-rpath,/usr/local/lib, with the renderer auto-enabled by
# __has_include(<webgpu/webgpu.h>). So this script fetches the pinned
# wgpu-native release, verifies its sha256, installs headers + shared
# lib into /usr/local (sudo only if needed), and builds with no
# BLOOD_CC wrapper at all.
#
# Usage:
#   blood/tools/build-gui-linux.sh [--entry NS.main] [--out PATH]
#                                  [--headless-png PATH] [--frames N]
#                                  [--bundle DIR] [--install-only]
# --install-only fetches/verifies/installs the pinned wgpu-native and
# exits without building (CI uses it so the pin lives only here).
# Env:
#   BLOOD_BIN    blood binary (default: blood from PATH)
#   WGPU_ZIP     pre-downloaded release zip (still sha256-verified)
#   WGPU_CACHE   download cache dir (default: ~/.cache/bluestar-blood)
#   WGPU_PREFIX  install prefix: /usr/local (default) or /usr only;
#                anything else is refused by Blood's confinement anyway
#   VK_DRIVER_FILES  passed through for --headless-png (e.g. lavapipe ICD)
# BLOOD_TOOLCHAIN/BLOOD_HOME/BLOOD_CACHE_DIR/TMPDIR are respected as-is.
set -eu

WGPU_VERSION="v29.0.1.1"
# SHA-256 por asset del release oficial v29.0.1.1 (upstream no publica
# checksums; pines verificados descargando el asset: x86_64 en la vía G,
# aarch64 en la vía BA el 2027-01-02). Si upstream rota un asset, la
# verificación falla cerrada y hay que re-auditar antes de subir el pin.
WGPU_SHA256_X86_64="95a4d90c071005a98d03eab348beaa6b07e16eb00d1dcdb9f8348f75eb97ec5a"
WGPU_SHA256_AARCH64="015fcdf1dbae82e614a783cc38017e5399ae0927a889fe9b69c9b664bc61b47a"
ENTRY="bluestar.gui.main.main"
OUT=""
PNG=""
FRAMES="2"
BUNDLE=""
INSTALL_ONLY=0

while [ $# -gt 0 ]; do
    case "$1" in
        --entry) ENTRY="$2"; shift 2 ;;
        --out) OUT="$2"; shift 2 ;;
        --headless-png) PNG="$2"; shift 2 ;;
        --frames) FRAMES="$2"; shift 2 ;;
        --bundle) BUNDLE="$2"; shift 2 ;;
        --install-only) INSTALL_ONLY=1; shift ;;
        -h|--help) sed -n '2,42p' "$0"; exit 0 ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
done

case "$(uname -m)" in
    x86_64|amd64)
        WGPU_ASSET="wgpu-linux-x86_64-release.zip"
        WGPU_SHA256="$WGPU_SHA256_X86_64" ;;
    aarch64|arm64)
        WGPU_ASSET="wgpu-linux-aarch64-release.zip"
        WGPU_SHA256="$WGPU_SHA256_AARCH64" ;;
    *)
        echo "error: no pinned wgpu-native asset/sha256 for $(uname -m) yet." >&2
        echo "Pin the matching upstream release asset + sha256 in this script first." >&2
        exit 2 ;;
esac
WGPU_URL="https://github.com/gfx-rs/wgpu-native/releases/download/${WGPU_VERSION}/${WGPU_ASSET}"

PREFIX="${WGPU_PREFIX:-/usr/local}"
case "$PREFIX" in
    /usr/local|/usr) ;;
    *) echo "error: WGPU_PREFIX must be /usr/local or /usr (Blood external-package confinement); got $PREFIX" >&2; exit 2 ;;
esac

SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
BLOOD_DIR=$(dirname "$SCRIPT_DIR")
[ -n "$OUT" ] || OUT="$BLOOD_DIR/build/bluestar-gui"
case "$OUT" in /*) ;; *) OUT="$PWD/$OUT" ;; esac
[ -z "$PNG" ] || case "$PNG" in /*) ;; *) PNG="$PWD/$PNG" ;; esac
[ -z "$BUNDLE" ] || case "$BUNDLE" in /*) ;; *) BUNDLE="$PWD/$BUNDLE" ;; esac

CACHE="${WGPU_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/bluestar-blood}"
ZIP="${WGPU_ZIP:-$CACHE/wgpu-native-${WGPU_VERSION}-${WGPU_ASSET}}"
if [ ! -f "$ZIP" ]; then
    mkdir -p "$(dirname "$ZIP")"
    echo "downloading $WGPU_URL"
    curl -fL --retry 3 -o "$ZIP.part" "$WGPU_URL"
    mv "$ZIP.part" "$ZIP"
fi
echo "verifying sha256 of $ZIP"
echo "$WGPU_SHA256  $ZIP" | sha256sum -c -

STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT INT TERM
unzip -q -o "$ZIP" -d "$STAGE"
for f in include/webgpu/webgpu.h include/webgpu/wgpu.h lib/libwgpu_native.so; do
    [ -f "$STAGE/$f" ] || { echo "error: $f missing in $ZIP" >&2; exit 1; }
done

# Install only what changed; sudo only when the prefix is not writable.
SUDO=""
if [ ! -w "$PREFIX" ] && [ "$(id -u)" -ne 0 ]; then SUDO="sudo"; fi
install_file() { # src dst mode
    if [ -f "$2" ] && cmp -s "$1" "$2"; then
        echo "up to date: $2"
    else
        $SUDO mkdir -p "$(dirname "$2")"
        $SUDO install -m "$3" "$1" "$2"
        echo "installed: $2"
    fi
}
install_file "$STAGE/include/webgpu/webgpu.h" "$PREFIX/include/webgpu/webgpu.h" 0644
install_file "$STAGE/include/webgpu/wgpu.h"   "$PREFIX/include/webgpu/wgpu.h"   0644
install_file "$STAGE/lib/libwgpu_native.so"   "$PREFIX/lib/libwgpu_native.so"   0755
# Refresh the loader cache when we can; the binary also carries
# RUNPATH=$PREFIX/lib from ui's package.blood, so this is belt & braces.
if [ -n "$SUDO" ]; then $SUDO ldconfig 2>/dev/null || true;
elif [ "$(id -u)" -eq 0 ]; then ldconfig 2>/dev/null || true; fi

if [ "$INSTALL_ONLY" -eq 1 ]; then
    echo "wgpu-native $WGPU_VERSION ($WGPU_ASSET) installed in $PREFIX (install-only)"
    exit 0
fi

mkdir -p "$(dirname "$OUT")"
echo "building $ENTRY -> $OUT"
# No BLOOD_CC wrapper: a wrapper -I outside the system trees is exactly
# what external-package confinement refuses (see header).
cd "$BLOOD_DIR"
env -u BLOOD_CC "${BLOOD_BIN:-blood}" build "$ENTRY" -o "$OUT"
echo "built: $OUT ($(wc -c < "$OUT") bytes)"
if command -v ldd >/dev/null 2>&1; then
    ldd "$OUT" | grep -E 'wgpu|not found' || true
fi

if [ -n "$BUNDLE" ]; then
    mkdir -p "$BUNDLE"
    cp "$OUT" "$BUNDLE/"
    cp "$PREFIX/lib/libwgpu_native.so" "$BUNDLE/"
    # wgpu-native is MIT OR Apache-2.0: ship its license notice with the
    # bundle, plus full texts if the release zip ever carries them (the
    # pinned v29.0.1.1 zip does not; see the notice for the gap) or if
    # they get vendored under tools/licenses/wgpu-native/.
    cp "$SCRIPT_DIR/licenses/wgpu-native-NOTICE.md" "$BUNDLE/LICENSE-wgpu-native.md"
    for lic in LICENSE-MIT LICENSE-APACHE LICENSE.txt LICENSE; do
        for lic_dir in "$STAGE" "$SCRIPT_DIR/licenses/wgpu-native"; do
            if [ -f "$lic_dir/$lic" ]; then
                mkdir -p "$BUNDLE/licenses"
                cp "$lic_dir/$lic" "$BUNDLE/licenses/wgpu-native-$lic"
            fi
        done
    done
    if command -v patchelf >/dev/null 2>&1; then
        patchelf --set-rpath '$ORIGIN' "$BUNDLE/$(basename "$OUT")"
        echo "bundled in $BUNDLE (rpath \$ORIGIN; wgpu-native license notice included)"
    else
        echo "bundled in $BUNDLE (no patchelf: run with LD_LIBRARY_PATH=$BUNDLE, or install wgpu in $PREFIX/lib; wgpu-native license notice included)"
    fi
fi

if [ -n "$PNG" ]; then
    mkdir -p "$(dirname "$PNG")"
    echo "headless render -> $PNG (frames $FRAMES)"
    # The native shell parses --headless-render from argv itself; no
    # display server needed, but a Vulkan ICD is (real driver or
    # lavapipe via VK_DRIVER_FILES).
    env -u DISPLAY -u WAYLAND_DISPLAY "$OUT" --headless-render "$PNG" --frames "$FRAMES"
    echo "png: $PNG ($(wc -c < "$PNG") bytes)"
fi
