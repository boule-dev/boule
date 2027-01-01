#!/bin/sh
# Builds the RBS parser as a shared library into artifacts/native. The version must match src/Boule.Verneuil/RbsSchema.g.cs.
# For another architecture: eng/build-rbs.sh linux-arm64 (or linux-x64), into artifacts/native/linux-arm64. CC names the cross compiler.
# For Alpine Linux linux-musl-x64 or linux-musl-arm64, for macOS osx-arm64 or osx-x64, for Windows win-x64 or win-arm64. Zig can do these on any system: CC="zig cc -target aarch64-macos" eng/build-rbs.sh osx-arm64,
# or -target x86_64-windows-gnu
# It also builds the program that starts Boule, from eng/launcher.c.
set -eu
VERSION=4.4.0
SHA256=4e33e5fb6735a0a0bae8acc726c34f0cc404c47dd0895ec27c0b317f59b5463a
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/rbs-$VERSION
OUT=$ROOT/artifacts/native${1:+/$1}
PREFIX=lib
EXT=so
LAUNCHER="boule -fPIE -pie -ldl"
SUM=sha256sum
command -v sha256sum >/dev/null || SUM="shasum -a 256" # macOS
case ${1:-} in
  '')
    CC=${CC:-cc}
    [ "$(uname)" != Darwin ] || EXT=dylib
    # the .NET of nix needs the C library of nix, which the program has to start with
    DOTNET=$(command -v dotnet || true)
    DOTNET=$(readlink -f "$DOTNET" 2>/dev/null || true)
    case $DOTNET in
      /nix/store/*)
        LOADER=$(grep -ao '/nix/store/[^[:cntrl:]]*/ld-linux[^[:cntrl:]]*' "$DOTNET" | head -1)
        [ -z "$LOADER" ] || LAUNCHER="$LAUNCHER -Wl,-dynamic-linker,$LOADER -Wl,-rpath,${LOADER%/*}" ;;
    esac ;;
  linux-arm64) CC=${CC:-aarch64-linux-gnu-gcc} ;;
  linux-x64) CC=${CC:-x86_64-linux-gnu-gcc} ;;
  linux-musl-arm64) CC=${CC:-aarch64-linux-musl-gcc} ;;
  linux-musl-x64) CC=${CC:-x86_64-linux-musl-gcc} ;;
  osx-arm64) CC=${CC:-cc -arch arm64}; EXT=dylib ;;
  osx-x64) CC=${CC:-cc -arch x86_64}; EXT=dylib ;;
  win-x64) CC=${CC:-x86_64-w64-mingw32-gcc}; PREFIX=; EXT=dll; LAUNCHER="boule.exe -municode" ;;
  win-arm64) CC=${CC:-aarch64-w64-mingw32-gcc}; PREFIX=; EXT=dll; LAUNCHER="boule.exe -municode" ;;
  *) echo "unknown platform $1" >&2; exit 2 ;;
esac
mkdir -p "$OUT"
$CC -O2 "$ROOT/eng/launcher.c" -o "$OUT/"$LAUNCHER # its name, then options
echo "built $OUT/${LAUNCHER%% *}"
# otherwise a library for macOS has the path of this directory in it
[ $EXT != dylib ] || CC="$CC -install_name @rpath/librbs.dylib"
mkdir -p "$WORK/gem"
[ -f "$WORK/rbs.gem" ] || curl -fsSL -o "$WORK/rbs.gem" "https://rubygems.org/downloads/rbs-$VERSION.gem"
echo "$SHA256  $WORK/rbs.gem" | $SUM -c - >/dev/null
tar -xf "$WORK/rbs.gem" -C "$WORK"
tar -xzf "$WORK/data.tar.gz" -C "$WORK/gem"
cd "$WORK/gem"
$CC -O2 -fPIC -shared -Iinclude -o "$OUT/${PREFIX}rbs.$EXT" "$ROOT/eng/rbs-annotation.c" "$ROOT/eng/macos-signals.c" "$ROOT/eng/heap-walk.c" "$ROOT/eng/outer-process.c" $(find src -name '*.c')
echo "built $OUT/${PREFIX}rbs.$EXT (rbs $VERSION)"
