#!/bin/sh
# Builds the Prism parser as a shared library into artifacts/native. The version must match src/Boule.Verneuil/Ast.g.cs.
# For another architecture: eng/build-prism.sh linux-arm64 (or linux-x64), into artifacts/native/linux-arm64. CC names the cross compiler.
set -eu
VERSION=1.8.2
SHA256=de088096c9a0e1f298edf2b2a84740ed54d56b5d60b88536f40831599d1116ef
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/prism-$VERSION
OUT=$ROOT/artifacts/native${1:+/$1}
case ${1:-} in
  '') CC=${CC:-cc} ;;
  linux-arm64) CC=${CC:-aarch64-linux-gnu-gcc} ;;
  linux-x64) CC=${CC:-x86_64-linux-gnu-gcc} ;;
  *) echo "unknown platform $1" >&2; exit 2 ;;
esac
mkdir -p "$WORK/gem" "$OUT"
[ -f "$WORK/prism.gem" ] || curl -fsSL -o "$WORK/prism.gem" "https://rubygems.org/downloads/prism-$VERSION.gem"
echo "$SHA256  $WORK/prism.gem" | sha256sum -c - >/dev/null
tar -xf "$WORK/prism.gem" -C "$WORK"
tar -xzf "$WORK/data.tar.gz" -C "$WORK/gem"
cd "$WORK/gem"
"$CC" -O2 -fPIC -shared -DPRISM_EXPORT_SYMBOLS -Iinclude -o "$OUT/libprism.so" src/*.c src/util/*.c
echo "built $OUT/libprism.so (prism $VERSION)"
