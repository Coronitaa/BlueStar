#!/bin/sh
# Verify-build the Linux webview shim (via N): compiles
# blood/native/webview/bs_webview_linux.c to an object under
# blood/native/linux-<arch>/ (gitignored, per-target layout) and
# reports whether the real WebKitGTK
# 6.0 backend or the honest stub was compiled. This is a verification
# step only; the Blood build links the .c source directly (see
# docs/WEBVIEW2_BRIDGE.md for the package.blood declaration).
#
# Usage: blood/tools/build-webview-native.sh [--out PATH] [--cc CC]
# Env:   CC (default cc), PKG_CONFIG (default pkg-config)
set -eu

SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
BLOOD_DIR=$(dirname "$SCRIPT_DIR")
SRC="$BLOOD_DIR/native/webview/bs_webview_linux.c"
case "$(uname -m)" in
    x86_64|amd64) HOST_ARCH=x64 ;;
    aarch64|arm64) HOST_ARCH=arm64 ;;
    *) HOST_ARCH=$(uname -m) ;;
esac
OUT="$BLOOD_DIR/native/linux-$HOST_ARCH/bs_webview_linux.o"
CC_BIN="${CC:-cc}"
PKG_CONFIG="${PKG_CONFIG:-pkg-config}"

while [ $# -gt 0 ]; do
    case "$1" in
        --out) OUT="$2"; shift 2 ;;
        --cc) CC_BIN="$2"; shift 2 ;;
        -h|--help) sed -n '2,13p' "$0"; exit 0 ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
done

mkdir -p "$(dirname "$OUT")"

if "$PKG_CONFIG" --exists webkitgtk-6.0 gtk4 libsoup-3.0 2>/dev/null; then
    echo "pkg-config: webkitgtk-6.0 $("$PKG_CONFIG" --modversion webkitgtk-6.0), gtk4 $("$PKG_CONFIG" --modversion gtk4), libsoup-3.0 $("$PKG_CONFIG" --modversion libsoup-3.0)"
    # shellcheck disable=SC2046
    "$CC_BIN" -std=c11 -Wall -Wextra -c "$SRC" -o "$OUT" \
        $("$PKG_CONFIG" --cflags webkitgtk-6.0 gtk4 libsoup-3.0)
    echo "compiled REAL WebKitGTK backend -> $OUT"
    echo "link libs for package.blood (pkg-config --libs):"
    "$PKG_CONFIG" --libs webkitgtk-6.0 gtk4 libsoup-3.0
    echo "c_flags for package.blood (pkg-config --cflags):"
    "$PKG_CONFIG" --cflags webkitgtk-6.0 gtk4 libsoup-3.0
else
    echo "warning: pkg-config cannot find webkitgtk-6.0/gtk4/libsoup-3.0;" >&2
    echo "warning: compiling the STUB path instead (backend unavailable)." >&2
    echo "warning: install the WebKitGTK 6.0 + GTK4 dev packages to verify" >&2
    echo "warning: the real backend (e.g. libwebkitgtk-6.0-dev libgtk-4-dev" >&2
    echo "warning: libsoup-3.0-dev on Debian/Ubuntu)." >&2
    "$CC_BIN" -std=c11 -Wall -Wextra -c "$SRC" -o "$OUT"
    echo "compiled STUB backend -> $OUT"
fi

if command -v nm >/dev/null 2>&1; then
    echo "exported symbols:"
    nm "$OUT" | grep ' T bs_webview_' || true
fi
