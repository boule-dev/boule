#!/bin/sh
# Builds the RBS parser as a shared library into artifacts/native. The version must match src/Boule.Verneuil/RbsSchema.g.cs.
# For another architecture: eng/build-rbs.sh linux-arm64 (or linux-x64), into artifacts/native/linux-arm64. CC names the cross compiler.
set -eu
VERSION=4.4.0
SHA256=4e33e5fb6735a0a0bae8acc726c34f0cc404c47dd0895ec27c0b317f59b5463a
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/rbs-$VERSION
OUT=$ROOT/artifacts/native${1:+/$1}
case ${1:-} in
  '') CC=${CC:-cc} ;;
  linux-arm64) CC=${CC:-aarch64-linux-gnu-gcc} ;;
  linux-x64) CC=${CC:-x86_64-linux-gnu-gcc} ;;
  *) echo "unknown platform $1" >&2; exit 2 ;;
esac
mkdir -p "$WORK/gem" "$OUT"
[ -f "$WORK/rbs.gem" ] || curl -fsSL -o "$WORK/rbs.gem" "https://rubygems.org/downloads/rbs-$VERSION.gem"
echo "$SHA256  $WORK/rbs.gem" | sha256sum -c - >/dev/null
tar -xf "$WORK/rbs.gem" -C "$WORK"
tar -xzf "$WORK/data.tar.gz" -C "$WORK/gem"
cd "$WORK/gem"
"$CC" -O2 -fPIC -shared -Iinclude -o "$OUT/librbs.so" "$ROOT/eng/rbs-annotation.c" $(find src -name '*.c')
echo "built $OUT/librbs.so (rbs $VERSION)"
