#!/bin/sh
# Builds the Prism parser as a shared library into artifacts/native. The version must match src/Boule.Verneuil/Ast.g.cs
# and lib/boule/syntax/nodes.rb of the standard library, which tools/generate-ast.py and tools/generate-syntax-nodes.py make.
# For another architecture: eng/build-prism.sh linux-arm64 (or linux-x64), into artifacts/native/linux-arm64. CC names the cross compiler.
# For Alpine Linux linux-musl-x64 or linux-musl-arm64, for macOS osx-arm64 or osx-x64, for Windows win-x64 or win-arm64. Zig can do these on any system: CC="zig cc -target aarch64-macos" eng/build-prism.sh osx-arm64,
# or -target x86_64-windows-gnu
set -eu
VERSION=1.8.2
SHA256=de088096c9a0e1f298edf2b2a84740ed54d56b5d60b88536f40831599d1116ef
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/prism-$VERSION
OUT=$ROOT/artifacts/native${1:+/$1}
PREFIX=lib
EXT=so
SUM=sha256sum
command -v sha256sum >/dev/null || SUM="shasum -a 256" # macOS
case ${1:-} in
  '') CC=${CC:-cc}; [ "$(uname)" != Darwin ] || EXT=dylib ;;
  linux-arm64) CC=${CC:-aarch64-linux-gnu-gcc} ;;
  linux-x64) CC=${CC:-x86_64-linux-gnu-gcc} ;;
  linux-musl-arm64) CC=${CC:-aarch64-linux-musl-gcc} ;;
  linux-musl-x64) CC=${CC:-x86_64-linux-musl-gcc} ;;
  osx-arm64) CC=${CC:-cc -arch arm64}; EXT=dylib ;;
  osx-x64) CC=${CC:-cc -arch x86_64}; EXT=dylib ;;
  win-x64) CC=${CC:-x86_64-w64-mingw32-gcc}; PREFIX=; EXT=dll ;;
  win-arm64) CC=${CC:-aarch64-w64-mingw32-gcc}; PREFIX=; EXT=dll ;;
  *) echo "unknown platform $1" >&2; exit 2 ;;
esac
# otherwise a library for macOS has the path of this directory in it
[ $EXT != dylib ] || CC="$CC -install_name @rpath/libprism.dylib"
mkdir -p "$WORK/gem" "$OUT"
[ -f "$WORK/prism.gem" ] || curl -fsSL -o "$WORK/prism.gem" "https://rubygems.org/downloads/prism-$VERSION.gem"
echo "$SHA256  $WORK/prism.gem" | $SUM -c - >/dev/null
tar -xf "$WORK/prism.gem" -C "$WORK"
tar -xzf "$WORK/data.tar.gz" -C "$WORK/gem"
cd "$WORK/gem"
$CC -O2 -fPIC -shared -DPRISM_EXPORT_SYMBOLS -Iinclude -o "$OUT/${PREFIX}prism.$EXT" src/*.c src/util/*.c
echo "built $OUT/${PREFIX}prism.$EXT (prism $VERSION)"
