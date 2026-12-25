#!/bin/sh
# Builds the RBS parser as a shared library into artifacts/native. The version must match src/Boule.Build/RbsSchema.g.cs.
set -eu
VERSION=4.4.0
SHA256=4e33e5fb6735a0a0bae8acc726c34f0cc404c47dd0895ec27c0b317f59b5463a
ROOT=$(cd "$(dirname "$0")/.." && pwd)
WORK=$ROOT/artifacts/rbs-$VERSION
mkdir -p "$WORK/gem" "$ROOT/artifacts/native"
[ -f "$WORK/rbs.gem" ] || curl -fsSL -o "$WORK/rbs.gem" "https://rubygems.org/downloads/rbs-$VERSION.gem"
echo "$SHA256  $WORK/rbs.gem" | sha256sum -c - >/dev/null
tar -xf "$WORK/rbs.gem" -C "$WORK"
tar -xzf "$WORK/data.tar.gz" -C "$WORK/gem"
cd "$WORK/gem"
"${CC:-cc}" -O2 -fPIC -shared -Iinclude -o "$ROOT/artifacts/native/librbs.so" "$ROOT/eng/rbs-annotation.c" $(find src -name '*.c')
echo "built artifacts/native/librbs.so (rbs $VERSION)"
